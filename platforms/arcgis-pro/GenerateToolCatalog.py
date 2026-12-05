"""Build a catalog of system tool signatures from the installed ArcPy wrappers."""

import argparse
import ast
import json
import os
import re
from pathlib import Path


SECTION = re.compile(r"^(INPUTS|OUTPUTS):\s*$")
PARAMETER = re.compile(r"^\s+(\w+)\s+(\([^)]+\)|\{[^}]+\}):")
LITERAL = "Literal"


def tool_key(function):
    for decorator in function.decorator_list:
        if (isinstance(decorator, ast.Call) and isinstance(decorator.func, ast.Name)
                and decorator.func.id == "gptooldoc" and decorator.args
                and isinstance(decorator.args[0], ast.Constant)
                and isinstance(decorator.args[0].value, str)):
            key = decorator.args[0].value
            if "_" in key:
                return key
    return None


def literal_choices(annotation):
    if annotation is None:
        return []
    choices = []
    for node in ast.walk(annotation):
        if isinstance(node, ast.Subscript) and isinstance(node.value, ast.Name) and node.value.id == LITERAL:
            arguments = node.slice.elts if isinstance(node.slice, ast.Tuple) else [node.slice]
            choices.extend(item.value for item in arguments if isinstance(item, ast.Constant) and isinstance(item.value, str))
    return list(dict.fromkeys(choices))


def describe(function, key):
    arguments = function.args.posonlyargs + function.args.args
    defaults = [None] * (len(arguments) - len(function.args.defaults)) + function.args.defaults
    argument_list = list(zip(arguments, defaults)) + list(zip(function.args.kwonlyargs, function.args.kw_defaults))
    doc = ast.get_docstring(function) or ""
    lines = doc.splitlines()
    syntax = lines[0].strip() if lines else f"{key}({', '.join(argument.arg for argument, _ in argument_list)})"
    head, _, tail = syntax.partition("(")
    if head != key or not tail:
        syntax = f"{key}({', '.join(argument.arg for argument, _ in argument_list)})"
        tail = syntax.split("(", 1)[1]
    metadata = {}
    direction = "Input"
    for line in lines[1:]:
        section = SECTION.match(line.strip())
        if section:
            direction = "Output" if section.group(1) == "OUTPUTS" else "Input"
            continue
        parameter = PARAMETER.match(line)
        if parameter:
            name, descriptor = parameter.groups()
            metadata[name] = (direction, descriptor[1:-1], descriptor.startswith("{"))
    params = []
    for index, (argument, default) in enumerate(argument_list):
        name = argument.arg
        direction, data_type, optional = metadata.get(name, (
            "Input", None, bool(re.search(r"\{\s*" + re.escape(name) + r"\b", tail))
        ))
        params.append({
            "index": index,
            "name": name,
            "label": name,
            "direction": direction,
            "type": "Optional" if optional else "Required",
            "dataType": data_type,
            "multiValue": bool(re.search(r"\b" + re.escape(name) + r"\s*;", tail)),
            "defaultValue": default.value if isinstance(default, ast.Constant) else None,
            "choices": literal_choices(argument.annotation),
        })
    short_name, alias = key.rsplit("_", 1)
    return {"tool": alias + "." + short_name, "syntax": syntax, "parameters": params}


def export_catalog(source, output, version):
    descriptions = {}
    for path in sorted(source.rglob("*.py")):
        text = path.read_text(encoding="utf-8-sig", errors="replace")
        if "@gptooldoc(" not in text:
            continue
        for node in ast.parse(text, filename=str(path)).body:
            if not isinstance(node, ast.FunctionDef):
                continue
            key = tool_key(node)
            if key:
                descriptions[key] = describe(node, key)
    if "ProjectRaster_management" not in descriptions or "CopyRaster_management" not in descriptions:
        raise RuntimeError("Installed ArcPy wrappers do not contain the required system tools.")
    catalog = {"version": version, "tools": sorted(descriptions, key=str.casefold), "descriptions": descriptions}
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix(".tmp")
    temporary.write_text(json.dumps(catalog, separators=(",", ":")), encoding="utf8")
    os.replace(temporary, output)
    print(f"ArcPy system tool catalog: {len(descriptions)} tools", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("version")
    arguments = parser.parse_args()
    export_catalog(arguments.source, arguments.output, arguments.version)
