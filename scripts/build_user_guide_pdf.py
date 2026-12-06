# -*- coding: utf-8 -*-
"""把 docs/用户使用手册.md 重排为带封面、目录、页眉页脚的 A4 PDF 手册。

流程：Markdown -> HTML -> Edge headless 打印 -> PyMuPDF 补页眉页脚与书签。
目录页码通过第一遍渲染后按标题文本定位得到，再渲染第二遍。

依赖：pip install pymupdf markdown-it-py；本机需安装 Microsoft Edge。

用法：
    python scripts/build_user_guide_pdf.py                 # 输出 docs/GISAgent-User-Guide-<版本>-zh.pdf
    python scripts/build_user_guide_pdf.py --version 0.11.2
    python scripts/build_user_guide_pdf.py --out D:/tmp/guide.pdf --keep-temp
"""

import argparse
import os
import re
import shutil
import subprocess
import tempfile
from pathlib import Path

try:
    import pymupdf as fitz  # PyMuPDF >= 1.24.3
except ImportError:  # 旧版 PyMuPDF 只提供 fitz 模块名
    import fitz
from markdown_it import MarkdownIt

ROOT = Path(__file__).resolve().parents[1]
MD_PATH = ROOT / "docs" / "用户使用手册.md"
DEFAULT_VERSION = "0.11.1"
EDGE_CANDIDATES = (
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
)

CSS = """
@page { size: A4; margin: 20mm 16mm 18mm 16mm; }
* { box-sizing: border-box; }
html, body { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
body {
  font-family: "Microsoft YaHei", "Segoe UI", sans-serif;
  font-size: 10.5pt; line-height: 1.65; color: #1e293b; margin: 0;
}
.cover {
  height: 257mm; padding: 22mm 12mm 16mm; border-radius: 6mm; color: #e2e8f0;
  background: linear-gradient(150deg, #071322 0%, #0b2233 55%, #07202b 100%);
  display: flex; flex-direction: column; position: relative; overflow: hidden;
}
.cover .brand { font-size: 11pt; letter-spacing: 6pt; color: #7dd3fc; font-weight: 700; }
.cover .kicker { margin-top: 10mm; font-size: 8.5pt; letter-spacing: 3pt; color: #2dd4bf; font-weight: 600; }
.cover h1 { font-size: 40pt; margin: 3mm 0 0; color: #f0f9ff; letter-spacing: -1pt; font-weight: 800; }
.cover .sub { font-size: 20pt; font-weight: 700; color: #e2e8f0; margin-top: 2mm; }
.cover .beta {
  display: inline-block; margin-top: 6mm; padding: 2mm 5mm; border-radius: 3mm;
  background: linear-gradient(92deg, #34d399, #22d3ee); color: #052e16;
  font-size: 11pt; font-weight: 700; letter-spacing: 1pt;
}
.cover .facts { margin-top: 12mm; padding: 0; list-style: none; font-size: 10pt; line-height: 2; color: #cbd5e1; }
.cover .facts b { color: #f8fafc; font-weight: 600; }
.cover .note {
  margin-top: 8mm; padding: 4mm 5mm; border-radius: 3mm; font-size: 9pt; line-height: 1.7;
  color: #bae6fd; background: rgba(8, 47, 73, .55); border: 1px solid rgba(56, 189, 248, .25);
}
.cover .credit { margin-top: 4mm; font-size: 8.5pt; color: #94a3b8; }
.cover .foot { margin-top: auto; font-size: 8.5pt; color: #64748b; }
.toc { page-break-before: always; }
.toc-title { font-size: 20pt; color: #0f172a; border-left: 5px solid #0d9488; padding-left: 10px; margin: 0 0 8mm; }
.toc ul { list-style: none; padding: 0; margin: 0; }
.toc li { font-size: 11pt; margin: 0 0 5mm; }
.toc a { color: #1e293b; text-decoration: none; display: flex; align-items: baseline; }
.toc .dots { flex: 1; border-bottom: 1px dotted #94a3b8; margin: 0 6px 3px; }
.toc .pg { color: #0f766e; font-weight: 700; min-width: 8mm; text-align: right; }
h2 {
  page-break-before: always; page-break-after: avoid;
  font-size: 18pt; color: #0f172a; margin: 0 0 5mm; padding-left: 10px;
  border-left: 5px solid #0d9488;
}
h3 { page-break-after: avoid; font-size: 13pt; color: #0f766e; margin: 7mm 0 3mm; }
p { margin: 3mm 0; }
ul, ol { margin: 3mm 0 3mm 6mm; padding-left: 4mm; }
li { margin: 1.5mm 0; }
table { width: 100%; border-collapse: collapse; margin: 4mm 0; font-size: 9.5pt; }
th, td { border: 1px solid #cbd5e1; padding: 2.5mm 3mm; text-align: left; vertical-align: top; }
th { background: #f1f5f9; color: #0f172a; font-weight: 700; }
tr { page-break-inside: avoid; }
body > table:nth-of-type(1) th:first-child,
body > table:nth-of-type(1) td:first-child { width: 27mm; white-space: nowrap; }
code { font-family: Consolas, "Courier New", monospace; font-size: 9pt; background: #f1f5f9; padding: 0.5mm 1.5mm; border-radius: 1mm; }
pre { background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 2mm; padding: 3mm 4mm; margin: 4mm 0; page-break-inside: avoid; }
pre code { background: none; padding: 0; font-size: 8.5pt; line-height: 1.6; }
blockquote {
  margin: 4mm 0; padding: 3mm 4mm; page-break-inside: avoid;
  border-left: 3px solid #f59e0b; background: #fffbeb; color: #92400e; font-size: 9.8pt;
}
blockquote p { margin: 1mm 0; }
"""


def find_edge(explicit=None):
    """定位 Edge 可执行文件：显式参数 > 环境变量 GISAGENT_EDGE > 常见安装位置 > PATH。"""
    if explicit:
        return Path(explicit)
    from_env = os.environ.get("GISAGENT_EDGE")
    if from_env:
        return Path(from_env)
    for candidate in EDGE_CANDIDATES:
        if Path(candidate).is_file():
            return Path(candidate)
    on_path = shutil.which("msedge")
    if on_path:
        return Path(on_path)
    raise FileNotFoundError(
        "未找到 Microsoft Edge，请用 --edge 指定 msedge.exe 路径，"
        "或设置环境变量 GISAGENT_EDGE。"
    )


def build_html(body, headings, page_map, version):
    """生成完整 HTML；page_map 为空时目录页码留空。"""
    toc_items = []
    for level, text, hid in headings:
        if level != 2:
            continue
        page = page_map.get(hid, "")
        toc_items.append(
            f'<li><a href="#{hid}"><span class="t">{text}</span>'
            f'<span class="dots"></span><span class="pg">{page}</span></a></li>'
        )
    toc = '<div class="toc"><div class="toc-title">目录</div><ul>' + "".join(toc_items) + "</ul></div>"
    cover = f"""
    <section class="cover">
      <div class="brand">MONSTER HERO</div>
      <div class="kicker">AI-NATIVE GIS ASSISTANT</div>
      <h1>GIS Agent</h1>
      <div class="sub">用户使用手册</div>
      <div class="beta">公测版（Beta）</div>
      <ul class="facts">
        <li><b>适用版本：</b>{version} 公测版</li>
        <li><b>适用宿主：</b>ArcMap 10.8（当前安装包）</li>
        <li><b>适用系统：</b>Windows 10 1809 或更高版本 / Windows 11，64 位</li>
        <li><b>内容：</b>安装教程 · 模型配置教程 · 功能使用指南</li>
      </ul>
      <div class="note">本手册中的模型服务均需用户自行配置；本项目不内置模型、接口地址或 API Key。</div>
      <div class="credit">基于 DeepSeek Harness（MIT）二次开发 · 产品品牌与界面为 Monster Hero</div>
      <div class="foot">https://github.com/AAA111-STA/gis-agent</div>
    </section>
    """
    return f"""<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"><style>{CSS}</style></head>
<body>{cover}{toc}{body}</body></html>"""


def render_pdf(html, edge, work_dir, html_path, pdf_path):
    html_path.write_text(html, encoding="utf-8")
    subprocess.run(
        [str(edge), "--headless", "--disable-gpu", "--no-pdf-header-footer",
         f"--user-data-dir={work_dir / 'edge-profile'}",
         "--virtual-time-budget=4000", f"--print-to-pdf={pdf_path}", html_path.as_uri()],
        check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    if not pdf_path.is_file():
        raise RuntimeError("Edge did not produce the PDF")
    return fitz.open(str(pdf_path))


def locate_headings(doc, headings):
    """按标题文本定位首次出现页（1 起）。"""
    page_map = {}
    for level, text, hid in headings:
        if level != 2:
            continue
        for index in range(2, len(doc)):
            if doc[index].search_for(text):
                page_map[hid] = index + 1
                break
    return page_map


def stamp(doc, headings, page_map, version):
    """补页眉、页脚、页码、元数据与书签。"""
    for index, page in enumerate(doc):
        if index == 0:
            continue
        width, height = page.rect.width, page.rect.height
        page.insert_text((45, 30), "Monster Hero GIS Agent · 用户使用手册",
                         fontname="china-s", fontsize=8, color=(0.45, 0.48, 0.53))
        right_text = f"v{version} 公测版（Beta）"
        right_width = fitz.get_text_length(right_text, fontname="china-s", fontsize=8)
        page.insert_text((width - 45 - right_width, 30), right_text,
                         fontname="china-s", fontsize=8, color=(0.45, 0.48, 0.53))
        page.draw_line(fitz.Point(45, 38), fitz.Point(width - 45, 38),
                       color=(0.85, 0.88, 0.91), width=0.5)
        number = f"第 {index + 1} 页"
        number_width = fitz.get_text_length(number, fontname="china-s", fontsize=8)
        page.insert_text(((width - number_width) / 2, height - 26), number,
                         fontname="china-s", fontsize=8, color=(0.55, 0.58, 0.62))

    doc.set_metadata({
        "title": f"Monster Hero GIS Agent 用户使用手册 v{version}（公测版 Beta）",
        "author": "Monster Hero",
        "subject": "ArcMap 10.8 安装、模型配置与功能使用指南",
        "keywords": "Monster Hero, GIS Agent, ArcMap, 公测版, Beta",
        "creator": "Monster Hero documentation build",
    })
    toc = [[1, "封面", 1], [1, "目录", 2]]
    for level, text, hid in headings:
        if level == 2 and hid in page_map:
            toc.append([1, text, page_map[hid]])
    doc.set_toc(toc)


def main():
    parser = argparse.ArgumentParser(description="生成 GIS Agent 用户使用手册 PDF")
    parser.add_argument("--version", default=DEFAULT_VERSION, help="手册版本号（默认 %(default)s）")
    parser.add_argument("--out", help="输出 PDF 路径（默认 docs/GISAgent-User-Guide-<版本>-zh.pdf）")
    parser.add_argument("--edge", help="msedge.exe 路径（默认自动探测）")
    parser.add_argument("--keep-temp", action="store_true", help="保留中间 HTML 与未加页眉的 PDF")
    args = parser.parse_args()

    version = args.version
    out_pdf = Path(args.out).resolve() if args.out else ROOT / "docs" / f"GISAgent-User-Guide-{version}-zh.pdf"
    out_pdf.parent.mkdir(parents=True, exist_ok=True)
    edge = find_edge(args.edge)

    text = MD_PATH.read_text(encoding="utf-8")
    md = MarkdownIt("commonmark", {"html": True}).enable(["table", "strikethrough"])
    body = md.render(text)
    if "<table>" not in body:
        raise RuntimeError("Markdown table rendering failed")

    headings = []

    def replace_heading(match):
        level = int(match.group(1))
        inner = match.group(2)
        plain = re.sub(r"<[^>]+>", "", inner)
        hid = f"sec{len(headings) + 1}"
        headings.append((level, plain, hid))
        return f'<h{level} id="{hid}">{inner}</h{level}>'

    body = re.sub(r"<h([23])>(.*?)</h\1>", replace_heading, body, flags=re.S)

    work_dir = Path(tempfile.mkdtemp(prefix="gisagent-manual-"))
    try:
        html_path = work_dir / "manual.html"
        pdf_path = work_dir / "manual.pdf"

        # 第一遍：确定每个一级章节的实际页码
        first = render_pdf(build_html(body, headings, {}, version), edge, work_dir, html_path, pdf_path)
        page_map = locate_headings(first, headings)
        first.close()

        # 第二遍：写入目录页码并补页眉页脚
        second = render_pdf(build_html(body, headings, page_map, version), edge, work_dir, html_path, pdf_path)
        stamp(second, headings, page_map, version)
        second.save(str(out_pdf), garbage=3, deflate=True)
        pages = len(second)
        second.close()
    finally:
        if args.keep_temp:
            print(f"TEMP={work_dir}")
        else:
            shutil.rmtree(work_dir, ignore_errors=True)

    print(f"PDF={out_pdf}")
    print(f"PAGES={pages}")
    print(f"SIZE={out_pdf.stat().st_size}")
    print("TOC=" + ", ".join(f"{t}:{page_map.get(h, '?')}" for lvl, t, h in headings if lvl == 2))


if __name__ == "__main__":
    main()
