"""Render the edited SVG scene with Matplotlib, preserving geometry and editable PDF text."""
from __future__ import annotations
import math
import os
from pathlib import Path
import re
import xml.etree.ElementTree as ET


def _number(value, default=0.):
    if value is None:
        return default
    match = re.fullmatch(r"\s*([-+]?\d*\.?\d+(?:[eE][-+]?\d+)?)(px|pt|mm|in)?\s*", str(value))
    if not match:
        raise ValueError("图形包含无效数值。")
    result = float(match[1]) * {None: 1., "px": 1., "pt": 96/72, "mm": 96/25.4, "in": 96}[match[2]]
    if not math.isfinite(result) or abs(result) > 1e8:
        raise ValueError("图形坐标或尺寸超出范围。")
    return result


def export_figure(request):
    xml = request.get("svg") or ""
    if len(xml.encode("utf-8")) > 16 * 1024 * 1024 or "<!" in xml:
        raise ValueError("SVG超过16 MB或包含不允许的声明。")
    root = ET.fromstring(xml)
    if root.tag.rsplit("}", 1)[-1] != "svg":
        raise ValueError("导出内容不是SVG图形。")
    output = Path(request["output"])
    if not output.is_absolute():
        raise ValueError("导出路径须为绝对路径。")
    fmt = str(request.get("format") or "pdf").lower()
    if fmt not in ("pdf", "png", "tiff"):
        raise ValueError("支持PDF、PNG与TIFF导出。")
    width, height = float(request.get("widthMm") or 170), float(request.get("heightMm") or 110)
    dpi = int(request.get("dpi") or 600)
    if not all(math.isfinite(v) for v in [width, height]) or not (30 <= width <= 600 and 30 <= height <= 600 and 72 <= dpi <= 1200):
        raise ValueError("图幅须在30–600 mm，分辨率在72–1200 DPI。")
    if width/25.4*dpi*height/25.4*dpi > 100_000_000:
        raise ValueError("导出超过一亿像素，请减小图幅或DPI。")
    cache = request.get("plotCache")
    if cache:
        os.environ["MPLCONFIGDIR"] = str(cache)
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    from matplotlib import patches, transforms, colors
    from matplotlib.font_manager import FontProperties
    from svgpath2mpl import parse_path
    import numpy as np
    matplotlib.rcParams.update({"pdf.fonttype": 42, "ps.fonttype": 42, "svg.fonttype": "none", "axes.unicode_minus": False})

    viewbox = [_number(x) for x in root.get("viewBox", "").replace(",", " ").split()]
    if len(viewbox) == 4:
        vx, vy, vw, vh = viewbox
    else:
        vx, vy, vw, vh = 0, 0, _number(root.get("width")), _number(root.get("height"))
    if vw <= 0 or vh <= 0:
        raise ValueError("SVG图幅无效。")
    scale_pt = width/25.4*72/vw
    fig = plt.figure(figsize=(width/25.4, height/25.4), dpi=dpi)
    ax = fig.add_axes([0, 0, 1, 1]); ax.set_xlim(vx, vx+vw); ax.set_ylim(vy+vh, vy); ax.axis("off")
    definitions = {node.get("id"): node for node in root.iter() if node.get("id")}
    rendered = 0

    def color(value, default="none"):
        value = default if value is None else value
        value = value.strip()
        if value in ("none", "transparent", ""):
            return "none"
        match = re.fullmatch(r"rgba?\(([^)]+)\)", value)
        if match:
            parts = [float(x.strip()) for x in match[1].split(",")]
            return tuple(v/255 for v in parts[:3]) + ((parts[3] if len(parts) == 4 else 1.),)
        return colors.to_rgba(value)

    def transform(value):
        result = transforms.Affine2D()
        for name, raw in re.findall(r"(matrix|translate|scale|rotate|skewX|skewY)\s*\(([^)]+)\)", value or ""):
            args = [_number(x) for x in re.split(r"[\s,]+", raw.strip())]
            current = transforms.Affine2D()
            if name == "matrix" and len(args) == 6:
                current = transforms.Affine2D.from_values(*args)
            elif name == "translate":
                current.translate(args[0], args[1] if len(args)>1 else 0)
            elif name == "scale":
                current.scale(args[0], args[1] if len(args)>1 else args[0])
            elif name == "rotate":
                if len(args) == 3:
                    current.rotate_deg_around(args[1], args[2], args[0])
                else:
                    current.rotate_deg(args[0])
            elif name in ("skewX", "skewY"):
                current.skew_deg(args[0] if name=="skewX" else 0, args[0] if name=="skewY" else 0)
            else:
                raise ValueError("SVG变换参数无效。")
            result = current + result
        return result

    def walk(node, inherited, parent, inherited_clip=None):
        nonlocal rendered
        tag = node.tag.rsplit("}", 1)[-1]
        if tag in ("defs", "title", "desc", "metadata", "script", "style", "image", "foreignObject"):
            return
        style = dict(inherited)
        for name in ["fill", "stroke", "stroke-width", "fill-opacity", "stroke-opacity", "opacity", "font-family", "font-size", "font-weight", "font-style", "text-anchor", "stroke-dasharray", "display", "visibility"]:
            if node.get(name) is not None:
                style[name] = node.get(name)
        for declaration in (node.get("style") or "").split(";"):
            if ":" in declaration:
                name, value = declaration.split(":", 1); style[name.strip()] = value.strip()
        if style.get("display") == "none" or style.get("visibility") == "hidden":
            return
        affine = transform(node.get("transform")) + parent
        clipped = inherited_clip
        clip_name = re.fullmatch(r"url\(#([^)]*)\)", node.get("clip-path") or "")
        if clip_name and clip_name[1] in definitions:
            definition = definitions[clip_name[1]]
            clip_rect = next((item for item in definition if item.tag.rsplit("}",1)[-1]=="rect"), None)
            if clip_rect is not None:
                clipped = patches.Rectangle((_number(clip_rect.get("x")), _number(clip_rect.get("y"))), _number(clip_rect.get("width")), _number(clip_rect.get("height")), transform=affine+ax.transData)
        alpha = max(0., min(1., _number(style.get("opacity"), 1.)))
        face, edge = color(style.get("fill"), "black"), color(style.get("stroke"))
        if face != "none":
            face = (*face[:3], face[3]*max(0.,min(1.,_number(style.get("fill-opacity"),1.)))*alpha)
        if edge != "none":
            edge = (*edge[:3], edge[3]*max(0.,min(1.,_number(style.get("stroke-opacity"),1.)))*alpha)
        lw = _number(style.get("stroke-width"),1.)*scale_pt
        obj = None
        if tag == "rect":
            obj = patches.Rectangle((_number(node.get("x")), _number(node.get("y"))), _number(node.get("width")), _number(node.get("height")))
        elif tag == "circle":
            obj = patches.Circle((_number(node.get("cx")), _number(node.get("cy"))), _number(node.get("r")))
        elif tag == "ellipse":
            obj = patches.Ellipse((_number(node.get("cx")), _number(node.get("cy"))), _number(node.get("rx"))*2, _number(node.get("ry"))*2)
        elif tag in ("polygon", "polyline"):
            points = [_number(x) for x in re.split(r"[\s,]+", (node.get("points") or "").strip()) if x]
            obj = patches.Polygon(np.array(points).reshape(-1,2), closed=tag=="polygon")
        elif tag == "line":
            from matplotlib.path import Path as MplPath
            obj = patches.PathPatch(MplPath([[_number(node.get("x1")),_number(node.get("y1"))],[_number(node.get("x2")),_number(node.get("y2"))]],[MplPath.MOVETO,MplPath.LINETO])); face="none"
        elif tag == "path" and node.get("d"):
            obj = patches.PathPatch(parse_path(node.get("d")))
        elif tag == "text":
            content = "".join(node.itertext())
            point = affine.transform([_number(node.get("x")), _number(node.get("y"))])
            matrix = affine.get_matrix(); angle = -math.degrees(math.atan2(matrix[1,0],matrix[0,0]))
            families = [name.strip().strip("\"'") for name in style.get("font-family", "Arial").split(",")]
            families += ["Microsoft YaHei", "DejaVu Sans"]
            font = FontProperties(family=list(dict.fromkeys(families)), size=max(1.,_number(style.get("font-size"),12)*scale_pt), weight=style.get("font-weight","normal"), style=style.get("font-style","normal"))
            obj = ax.text(point[0],point[1],content,fontproperties=font,color=face if face!="none" else "black",ha={"start":"left","middle":"center","end":"right"}.get(style.get("text-anchor"),"left"),va="baseline",rotation=angle,rotation_mode="anchor",zorder=rendered+1)
        if obj is not None:
            if tag != "text":
                obj.set_facecolor(face); obj.set_edgecolor(edge); obj.set_linewidth(max(0.,lw)); obj.set_transform(affine+ax.transData);obj.set_zorder(rendered+1)
                dash = style.get("stroke-dasharray")
                if dash and dash != "none":
                    values=[_number(v)*scale_pt for v in re.split(r"[,\s]+",dash) if v]
                    if values and sum(values)>0: obj.set_linestyle((0,values))
                ax.add_patch(obj)
            if clipped is not None:
                obj.set_clip_path(clipped)
            rendered += 1
        if tag != "text":
            for child in node:
                walk(child,style,affine,clipped)

    try:
        background = dict(part.split(":",1) for part in root.get("style","").split(";") if ":" in part).get("background", "#ffffff")
        fig.patch.set_facecolor(color(background))
        walk(root, {}, transforms.Affine2D())
        if rendered == 0:
            raise ValueError("图形没有可导出的元素。")
        output.parent.mkdir(parents=True,exist_ok=True)
        temporary = output.with_name(output.name+".exporting."+fmt)
        extra = {"pil_kwargs":{"compression":"tiff_lzw"}} if fmt=="tiff" else {}
        fig.savefig(temporary,format=fmt,dpi=dpi,facecolor=fig.get_facecolor(),**extra)
        if temporary.stat().st_size < 100:
            raise ValueError("导出文件不完整。")
        temporary.replace(output)
        return {"output":str(output),"format":fmt,"widthMm":width,"heightMm":height,"dpi":dpi,"elements":rendered,"backend":"Matplotlib SVG-scene","editablePdfText":fmt=="pdf"}
    finally:
        plt.close(fig)
