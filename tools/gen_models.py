#!/usr/bin/env python3
"""Generate C# models from the InterlinedList OpenAPI document.

Usage: python3 tools/gen_models.py [openapi.json] [output.cs]

Defaults: tools/contracts/openapi.json -> src/InterlinedList.Core/Models/Generated/Models.g.cs

Rules:
- Every `components.schemas` object becomes a class; nested inline objects become
  `{Parent}{Property}` classes.
- Inline JSON request bodies become `{OperationId}Body`; inline success responses that
  aren't a plain `{data, page}` collection become `{OperationId}Response`.
- Properties are nullable unless required and non-nullable. Enums stay strings (the API
  adds enum values within /v1). Unions (anyOf/oneOf) become JsonElement.
- Each class keeps unknown fields in `ExtensionData` so they survive a round trip.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "tools/contracts/openapi.json"
OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else ROOT / "src/InterlinedList.Core/Models/Generated/Models.g.cs"

doc = json.loads(SRC.read_text())
schemas = doc["components"]["schemas"]

classes = {}  # name -> (description, [props])
order = []


def pascal(name: str) -> str:
    parts = re.split(r"[^0-9A-Za-z]+", name)
    out = "".join(p[:1].upper() + p[1:] for p in parts if p)
    if not out or out[0].isdigit():
        out = "N" + out
    return out


def class_name(schema_name: str) -> str:
    return pascal(schema_name)


def comment(text: str | None, indent: str) -> str:
    if not text:
        return ""
    first = text.strip().split("\n")[0]
    first = first.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
    return f"{indent}/// <summary>{first}</summary>\n"


def is_nullable_type(s: dict) -> bool:
    t = s.get("type")
    if isinstance(t, list) and "null" in t:
        return True
    for key in ("anyOf", "oneOf"):
        if key in s and any(x.get("type") == "null" for x in s[key]):
            return True
    return False


def non_null(s: dict) -> dict:
    """Strip a `null` alternative from a type array or union."""
    t = s.get("type")
    if isinstance(t, list):
        rest = [x for x in t if x != "null"]
        s = dict(s)
        s["type"] = rest[0] if len(rest) == 1 else rest
        return s
    for key in ("anyOf", "oneOf"):
        if key in s:
            rest = [x for x in s[key] if x.get("type") != "null"]
            if len(rest) == 1:
                merged = dict(rest[0])
                for k, v in s.items():
                    if k not in (key,) and k not in merged:
                        merged[k] = v
                return merged
    return s


def cs_type(s: dict, ctx: str) -> str:
    """Return the C# type (without trailing ?) for a schema."""
    s = non_null(s)
    if "$ref" in s:
        ref = s["$ref"].split("/")[-1]
        target = schemas.get(ref, {})
        if target.get("properties") or target.get("type") == "object" and not target.get("additionalProperties"):
            return class_name(ref)
        if target.get("type") == "object":
            return cs_type(target, class_name(ref))
        # enums, unions, arrays and scalars resolve to their underlying type
        return cs_type(target, class_name(ref))
    if "anyOf" in s or "oneOf" in s or "allOf" in s:
        return "JsonElement"
    if "const" in s and "type" not in s:
        return "string"
    t = s.get("type")
    if isinstance(t, list):
        return "JsonElement"
    if t == "string":
        if s.get("format") == "date-time":
            return "DateTimeOffset"
        return "string"
    if t == "integer":
        return "long"
    if t == "number":
        return "double"
    if t == "boolean":
        return "bool"
    if t == "array":
        item = s.get("items", {})
        return f"List<{cs_type(item, ctx + 'Item')}>"
    if t == "object" or "properties" in s:
        props = s.get("properties")
        if props:
            register(ctx, s)
            return ctx
        ap = s.get("additionalProperties")
        if isinstance(ap, dict) and ap:
            return f"Dictionary<string, {cs_type(ap, ctx + 'Value')}>"
        return "Dictionary<string, JsonElement>"
    return "JsonElement"


VALUE_TYPES = {"long", "double", "bool", "DateTimeOffset", "JsonElement"}


def register(name: str, s: dict):
    if name in classes:
        return
    classes[name] = None  # reserve to stop recursion
    order.append(name)
    required = set(s.get("required", []))
    props = []
    used = set()
    for pname, ps in (s.get("properties") or {}).items():
        prop = pascal(pname)
        if prop == name:
            prop += "Value"
        while prop in used:
            prop += "_"
        used.add(prop)
        t = cs_type(ps, name + pascal(pname))
        nullable = (pname not in required) or is_nullable_type(ps)
        props.append((pname, prop, t, nullable, ps.get("description")))
    classes[name] = (s.get("description"), props)


# 1) Component schemas
for sname, s in schemas.items():
    cname = class_name(sname)
    if s.get("type") == "object" or "properties" in s:
        if s.get("properties"):
            register(cname, s)
        else:
            classes.setdefault(cname, (s.get("description"), []))
            if cname not in order:
                order.append(cname)

# 2) Inline request bodies and responses
for path, ops in doc["paths"].items():
    for method, op in ops.items():
        if method not in ("get", "post", "put", "patch", "delete"):
            continue
        op_id = op.get("operationId")
        if not op_id or path.startswith(("/v1/admin", "/hooks")):
            continue
        body = op.get("requestBody", {}).get("content", {}).get("application/json", {}).get("schema")
        if body and "$ref" not in body and body.get("properties"):
            register(pascal(op_id) + "Body", body)
        for code, resp in op.get("responses", {}).items():
            if not code.startswith("2"):
                continue
            rs = resp.get("content", {}).get("application/json", {}).get("schema")
            if not rs or "$ref" in rs or not rs.get("properties"):
                continue
            keys = set(rs["properties"])
            if keys <= {"data", "page"}:
                continue  # Page<T> / DataList<T>
            register(pascal(op_id) + "Response", rs)

lines = [
    "// <auto-generated>",
    "// Generated by tools/gen_models.py from tools/contracts/openapi.json. Don't edit by hand;",
    "// regenerate with `python3 tools/gen_models.py`.",
    "// </auto-generated>",
    "#nullable enable",
    "using System.Text.Json;",
    "using System.Text.Json.Serialization;",
    "",
    "namespace InterlinedList.Core.Models;",
    "",
]
for name in order:
    desc, props = classes[name]
    lines.append(comment(desc, "").rstrip("\n")) if desc else None
    lines.append(f"public sealed partial class {name}")
    lines.append("{")
    for pname, prop, t, nullable, pdesc in props:
        if pdesc:
            lines.append(comment(pdesc, "    ").rstrip("\n"))
        lines.append(f'    [JsonPropertyName("{pname}")]')
        if nullable:
            lines.append(f"    public {t}? {prop} {{ get; set; }}")
        elif t == "string":
            lines.append(f"    public string {prop} {{ get; set; }} = \"\";")
        elif t.startswith("List<") or t.startswith("Dictionary<"):
            lines.append(f"    public {t} {prop} {{ get; set; }} = new();")
        elif t in VALUE_TYPES:
            lines.append(f"    public {t} {prop} {{ get; set; }}")
        else:
            lines.append(f"    public {t} {prop} {{ get; set; }} = new();")
        lines.append("")
    lines.append("    [JsonExtensionData]")
    lines.append("    public Dictionary<string, JsonElement>? ExtensionData { get; set; }")
    lines.append("}")
    lines.append("")

OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text("\n".join(l for l in lines if l is not None))
print(f"wrote {len(order)} classes to {OUT.relative_to(ROOT)}")
