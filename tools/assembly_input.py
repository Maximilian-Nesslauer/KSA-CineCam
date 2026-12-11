#!/usr/bin/env python3
"""Writes the assembly input of a KSA vehicle from its vehicle.xml, for the assembly planner of CineCam.

Python 3.11 or later, standard library only. Run it with python -I:

  python -I assembly_input.py VEHICLE.XML --content DIR [--content DIR ...] [-o OUT.JSON]

Give the game folder Content/Core first and then the folder of each mod that the vehicle uses. The tool
reads the Part and SubPart rows of every XML file in these folders, the glTF meshes of every GLB file in
them, and writes one JSON document:

- one row for each full part, in the order of the PartRef elements (the root is key 0), with its final
  pose in the vehicle assembly frame, the box of its meshes in that frame, the kind of joint to its tree
  parent, tags and a symmetry group;
- one row for each tree edge that an enabled decoupler separates.

The box of a part comes from the meshes of its MeshView components (the glTF POSITION accessor min and
max) through the subpart and part transforms. A part without a MeshView mesh uses its PartModel mesh, and
a part without any mesh gets a 0.5 m cube with a warning. Warnings go to stderr.
"""

import argparse
import glob
import json
import math
import os
import struct
import sys
import xml.etree.ElementTree as ET

VERSION = 1

ENGINE_ELEMENTS = {"RocketEngineControllers", "Rockets", "SolidGrainSegment", "SolidRocketMotors"}
COMMAND_COMPONENTS = {"Control", "Avionics", "IVASeat"}
GROUND_WORDS = ("holddown", "strongback", "clamp", "tower", "ground", "launchpad")
TAG_ORDER = ("engine", "tank", "decoupler", "command", "leg", "rcs", "ground", "interior")

# A connector of a decoupler and the connector of the other part lie at the same point when the link is
# real. A saved index that names another connector of a newer template gives two points far apart.
STALE_LINK_METRES = 0.3


class UsageError(Exception):
    pass


#region Maths

def quat_from_xyz(x, y, z):
    """The rotation of the game for Euler angles in radians, the same as QuaternionEx.CreateFromXyzRadians.

    It turns about X first, then about Y, then about Z, all about the fixed axes.
    """
    cx, cy, cz = math.cos(x / 2.0), math.cos(y / 2.0), math.cos(z / 2.0)
    sx, sy, sz = math.sin(x / 2.0), math.sin(y / 2.0), math.sin(z / 2.0)
    return (sx * cy * cz - cx * sy * sz,
            cx * sy * cz + sx * cy * sz,
            cx * cy * sz - sx * sy * cz,
            cx * cy * cz + sx * sy * sz)


def quat_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + bw * ax + ay * bz - az * by,
            aw * by + bw * ay + az * bx - ax * bz,
            aw * bz + bw * az + ax * by - ay * bx,
            aw * bw - ax * bx - ay * by - az * bz)


def quat_rotate(q, v):
    x, y, z, w = q
    # v + 2 w (q x v) + 2 q x (q x v)
    tx = 2.0 * (y * v[2] - z * v[1])
    ty = 2.0 * (z * v[0] - x * v[2])
    tz = 2.0 * (x * v[1] - y * v[0])
    return (v[0] + w * tx + (y * tz - z * ty),
            v[1] + w * ty + (z * tx - x * tz),
            v[2] + w * tz + (x * ty - y * tx))


class Pose:
    """Scale, then rotation, then translation, as the part matrices of the game."""

    def __init__(self, position=(0.0, 0.0, 0.0), rotation=(0.0, 0.0, 0.0, 1.0), scale=(1.0, 1.0, 1.0)):
        self.position = position
        self.rotation = rotation
        self.scale = scale

    def apply(self, v):
        s = (v[0] * self.scale[0], v[1] * self.scale[1], v[2] * self.scale[2])
        r = quat_rotate(self.rotation, s)
        return (r[0] + self.position[0], r[1] + self.position[1], r[2] + self.position[2])


def box_corners(lo, hi):
    return [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])]


def grow(box, point):
    if box is None:
        return [list(point), list(point)]
    for i in range(3):
        box[0][i] = min(box[0][i], point[i])
        box[1][i] = max(box[1][i], point[i])
    return box

#endregion


#region Content

def read_vector(element, default=0.0):
    if element is None:
        return None
    return tuple(float(element.get(axis, default)) for axis in "XYZ")


def read_transform(element):
    """Reads Position, Rotation (Euler radians) and Scale of a Transform element."""
    if element is None:
        return Pose()
    position = read_vector(element.find("Position")) or (0.0, 0.0, 0.0)
    euler = read_vector(element.find("Rotation")) or (0.0, 0.0, 0.0)
    scale = read_vector(element.find("Scale"), 1.0) or (1.0, 1.0, 1.0)
    return Pose(position, quat_from_xyz(*euler), scale)


def new_row(row_id):
    return {
        "id": row_id, "parent": None, "displayName": None, "subparts": [], "connectors": [],
        "decouplers": [], "components": set(), "engine": False, "editorTags": set(),
        "meshViews": [], "partModels": [], "internals": [],
    }


def merge_row(row, element):
    if element.get("Parent"):
        row["parent"] = element.get("Parent")
    if element.get("DisplayName"):
        row["displayName"] = element.get("DisplayName")
    for child in element:
        if child.tag in ENGINE_ELEMENTS:
            row["engine"] = True
    tags = element.find("EditorTags")
    if tags is not None:
        for tag in tags.findall("EditorTag"):
            if tag.get("Ref"):
                row["editorTags"].add(tag.get("Ref"))
    subparts = element.find("SubParts")
    if subparts is not None:
        for sub in subparts.findall("SubPart"):
            key = sub.get("Key")
            row["subparts"] = [s for s in row["subparts"] if s[0] != key]
            if sub.get("Modify") not in ("Remove", "RemoveIfExists"):
                row["subparts"].append((key, sub.get("Ref"), read_transform(sub.find("Transform"))))
    connectors = element.find("Connectors")
    if connectors is not None:
        for c in connectors.findall("Connector"):
            key = c.get("Key")
            existing = next((x for x in row["connectors"] if x["key"] == key), None)
            if c.get("Modify") in ("Remove", "RemoveIfExists"):
                if existing is not None:
                    row["connectors"].remove(existing)
                continue
            if existing is None:
                existing = {"key": key, "pose": None, "flags": set(), "caps": set()}
                row["connectors"].append(existing)
            transform = c.find("Transform")
            if transform is not None:
                existing["pose"] = read_transform(transform)
            existing["flags"] |= set((c.findtext("Flags") or "").replace(",", " ").split())
            existing["caps"] |= set((c.findtext("Capabilities") or "").replace(",", " ").split())
    components = element.find("Components")
    if components is not None:
        for comp in components:
            if comp.get("Modify") in ("Remove", "RemoveIfExists"):
                continue
            row["components"].add(comp.tag)
            if comp.tag in ENGINE_ELEMENTS:
                row["engine"] = True
            if comp.tag == "Decoupler":
                connector = comp.find("Connector")
                row["decouplers"].append(connector.get("KeyRef") if connector is not None else None)
            elif comp.tag == "MeshView":
                row["meshViews"] += [m.get("Ref") for m in comp.findall("Mesh") if m.get("Ref")]
            elif comp.tag == "PartModel":
                row["partModels"] += [m.get("Ref") for m in comp.findall("Mesh") if m.get("Ref")]
            elif comp.tag == "AttachedInternal":
                row["internals"] += [m.get("Ref") for m in comp.findall("Internal") if m.get("Ref")]


def xml_files(folders):
    files = []
    for folder in folders:
        found = sorted(glob.glob(os.path.join(folder, "**", "*.xml"), recursive=True))
        # The base rows of the asset files come before the patches of the game data files.
        found.sort(key=lambda f: 0 if "Assets" in os.path.basename(f) else 1)
        files += found
    return files


def load_templates(folders):
    rows = {}
    for path in xml_files(folders):
        try:
            root = ET.parse(path).getroot()
        except ET.ParseError:
            continue
        if root.tag in ("VehicleSaveData",):
            continue
        for element in root:
            if element.tag not in ("Part", "SubPart"):
                continue
            row_id = element.get("Id")
            if not row_id:
                continue
            if element.get("Modify") in ("Remove", "RemoveIfExists"):
                rows.pop(row_id, None)
                continue
            row = rows.get(row_id)
            if row is None:
                row = rows[row_id] = new_row(row_id)
            merge_row(row, element)
    return rows


def resolve(rows, row_id, depth=0):
    """A row with a Parent attribute takes the lists of its parent where its own are empty."""
    row = rows.get(row_id)
    if row is None or depth > 8:
        return row
    if row["parent"] and row["parent"] in rows and row["parent"] != row_id:
        base = resolve(rows, row["parent"], depth + 1)
        merged = dict(row)
        for field in ("subparts", "connectors", "decouplers", "meshViews", "partModels", "internals"):
            merged[field] = row[field] or base[field]
        merged["components"] = row["components"] | base["components"]
        merged["editorTags"] = row["editorTags"] | base["editorTags"]
        merged["engine"] = row["engine"] or base["engine"]
        merged["displayName"] = row["displayName"] or base["displayName"]
        return merged
    return row


def read_glb_meshes(path):
    """Returns {mesh name: (min, max)} from the JSON chunk of a GLB file, without the binary chunk."""
    out = {}
    try:
        with open(path, "rb") as handle:
            header = handle.read(20)
            if len(header) < 20 or header[:4] != b"glTF":
                return out
            chunk_length, chunk_type = struct.unpack_from("<II", header, 12)
            if chunk_type != 0x4E4F534A:
                return out
            document = json.loads(handle.read(chunk_length).decode("utf-8"))
    except (OSError, ValueError, UnicodeDecodeError):
        return out
    accessors = document.get("accessors", [])
    for mesh in document.get("meshes", []):
        name = mesh.get("name")
        if not name:
            continue
        box = None
        for primitive in mesh.get("primitives", []):
            index = primitive.get("attributes", {}).get("POSITION")
            if index is None or index >= len(accessors):
                continue
            accessor = accessors[index]
            if "min" in accessor and "max" in accessor:
                box = grow(box, accessor["min"])
                box = grow(box, accessor["max"])
        if box is not None:
            out[name] = (tuple(box[0]), tuple(box[1]))
    return out


def load_meshes(folders):
    meshes = {}
    for folder in folders:
        for path in sorted(glob.glob(os.path.join(folder, "**", "*.glb"), recursive=True)):
            meshes.update(read_glb_meshes(path))
    return meshes

#endregion


#region Vehicle

class PartRecord:
    def __init__(self, element, key, parent):
        self.element = element
        self.key = key
        self.parent = parent
        self.children = []
        self.local_id = element.get("LocalInstanceId")
        self.template_id = element.get("InstanceOf") or ""
        self.pose = read_transform(element.find("Transform"))
        self.links = []  # (connector index, other local id)
        for ref in element.findall("PartConnectorRef"):
            try:
                self.links.append((int(ref.get("Index")), ref.get("ConnectedLocalInstanceId")))
            except (TypeError, ValueError):
                pass


def read_vehicle(path):
    try:
        root = ET.parse(path).getroot()
    except (OSError, ET.ParseError) as error:
        raise UsageError("cannot read %s: %s" % (path, error))
    top = root.find("RootPartRef")
    if top is None:
        raise UsageError("%s has no RootPartRef" % path)
    parts = []

    def walk(element, parent):
        record = PartRecord(element, len(parts), parent)
        parts.append(record)
        if parent is not None:
            parent.children.append(record)
        for child in element.findall("PartRef"):
            walk(child, record)

    walk(top, None)
    return root.get("Id") or os.path.basename(os.path.dirname(os.path.abspath(path))), parts


def module_data(element, tag):
    """The save data elements of one module kind of a part and its SubPartRef children, in file order."""
    out = [e for e in element if e.tag == tag]
    for sub in element.findall("SubPartRef"):
        out += [e for e in sub if e.tag == tag]
    return out

#endregion


#region Build

class Builder:
    def __init__(self, rows, meshes, warn):
        self.rows = rows
        self.meshes = meshes
        self.warn = warn
        self.internal_ids = set()
        for row in rows.values():
            self.internal_ids.update(row["internals"])

    def template(self, template_id):
        return resolve(self.rows, template_id)

    def mesh_box(self, template, pose_chain, field, box, depth=0):
        """Grows box by the meshes of one row and its subparts, each through its chain of poses."""
        found = False
        for name in template[field]:
            bounds = self.meshes.get(name)
            if bounds is None:
                continue
            found = True
            for corner in box_corners(*bounds):
                point = corner
                for pose in pose_chain:
                    point = pose.apply(point)
                box = grow(box, point)
        if depth < 4:
            for (_key, ref, pose) in template["subparts"]:
                sub = self.template(ref)
                if sub is None:
                    continue
                box, sub_found = self.mesh_box(sub, [pose] + pose_chain, field, box, depth + 1)
                found = found or sub_found
        return box, found

    def bounds(self, record, template):
        if template is not None:
            for field in ("meshViews", "partModels"):
                box, found = self.mesh_box(template, [record.pose], field, None)
                if found:
                    if field != "meshViews":
                        self.warn("part %s (%s) has no MeshView mesh, the box uses its PartModel mesh"
                                  % (record.local_id, record.template_id))
                    return box
        self.warn("part %s (%s) has no mesh, it gets a 0.5 m cube" % (record.local_id, record.template_id))
        p = record.pose.position
        return [[p[0] - 0.25, p[1] - 0.25, p[2] - 0.25], [p[0] + 0.25, p[1] + 0.25, p[2] + 0.25]]

    def all_rows(self, template, depth=0):
        """The row and the rows of its subparts."""
        if template is None:
            return []
        out = [template]
        if depth < 4:
            for (_key, ref, _pose) in template["subparts"]:
                out += self.all_rows(self.template(ref), depth + 1)
        return out

    def tags(self, record, template):
        rows = self.all_rows(template)
        components = set()
        editor = set()
        engine = False
        for row in rows:
            components |= row["components"]
            editor |= row["editorTags"]
            engine = engine or row["engine"]
        tid = record.template_id
        low = tid.lower()
        tags = set()
        if components & COMMAND_COMPONENTS:
            tags.add("command")
        if "Tank" in components:
            tags.add("tank")
        if any(row["decouplers"] for row in rows):
            tags.add("decoupler")
        if "Leg" in tid or "Landing" in editor:
            tags.add("leg")
        if "rcs" in low or "RCS" in editor:
            tags.add("rcs")
        elif engine or record.element.find("EngineController") is not None:
            # RCS blocks carry rocket rows too, but only a main engine makes a piece a stage.
            tags.add("engine")
        if any(word in low for word in GROUND_WORDS):
            tags.add("ground")
        if tid in self.internal_ids:
            tags.add("interior")
        return [t for t in TAG_ORDER if t in tags]

    @staticmethod
    def connector(template, index):
        if template is None or index < 0 or index >= len(template["connectors"]):
            return None
        return template["connectors"][index]

    def joint(self, record, template, tags):
        if record.parent is None:
            return "none"
        if "interior" in tags:
            return "internal"
        parent = record.parent
        parent_template = self.template(parent.template_id)
        flags = set()
        linked = False
        for (index, other) in record.links:
            if other == parent.local_id:
                linked = True
                c = self.connector(template, index)
                if c is not None:
                    flags |= c["flags"]
        for (index, other) in parent.links:
            if other == record.local_id:
                linked = True
                c = self.connector(parent_template, index)
                if c is not None:
                    flags |= c["flags"]
        if "Internal" in flags:
            return "internal"
        if not linked or flags & {"ToSurface", "FromSurface"}:
            return "surface"
        return "stack"

    def connector_point(self, record, template, key):
        c = next((x for x in template["connectors"] if x["key"] == key), None) if template else None
        if c is None:
            return None
        local = c["pose"].position if c["pose"] is not None else (0.0, 0.0, 0.0)
        return record.pose.apply(local)

    def cuts(self, record, template, by_local, boxes):
        """The tree edges that the enabled decouplers of a part separate."""
        if template is None:
            return []
        keys = []
        for row in self.all_rows(template):
            keys += row["decouplers"]
        if not keys:
            return []
        data = module_data(record.element, "DecouplerData")
        fallback_sequence = int(record.element.get("Sequence") or 0)
        out = []
        for i, key in enumerate(keys):
            enabled = True
            sequence = fallback_sequence
            if i < len(data):
                enabled = (data[i].get("Enabled") or "true").lower() != "false"
                sequence = int(data[i].get("Sequence") or sequence)
            if not enabled or key is None:
                continue
            other = None
            for (index, other_id) in record.links:
                c = self.connector(template, index)
                if c is not None and c["key"] == key:
                    other = by_local.get(other_id)
                    break
            if other is None:
                other = self.surface_mount_target(record, template, key)
            if other is None:
                continue
            if other is not record.parent and other not in record.children:
                self.warn("decoupler of part %s links to part %s, which is not a tree neighbor; no cut"
                          % (record.local_id, other.local_id))
                continue
            if not self.link_is_real(record, template, key, other, boxes):
                continue
            out.append((record.key, other.key, sequence))
        return out

    def surface_mount_target(self, record, template, key):
        """A part with no saved link to its parent hangs on its one free ToSurface connector (Part.Connection.ConnectSurfaceMount)."""
        if record.parent is None:
            return None
        if any(other == record.parent.local_id for (_i, other) in record.links):
            return None
        if any(other == record.local_id for (_i, other) in record.parent.links):
            return None
        surface = [c for c in template["connectors"] if "ToSurface" in c["flags"]]
        if len(surface) == 1 and surface[0]["key"] == key:
            return record.parent
        return None

    def link_is_real(self, record, template, key, other, boxes):
        point = self.connector_point(record, template, key)
        if point is None:
            return True
        other_template = self.template(other.template_id)
        for (index, other_id) in other.links:
            if other_id != record.local_id:
                continue
            c = self.connector(other_template, index)
            if c is None:
                continue
            there = self.connector_point(other, other_template, c["key"])
            if there is not None and math.dist(point, there) > STALE_LINK_METRES:
                self.warn("decoupler %s of part %s and connector %s of part %s are %.2f m apart; the saved link is "
                          "stale, no cut" % (key, record.local_id, c["key"], other.local_id, math.dist(point, there)))
                return False
            return True
        lo, hi = boxes[other.key]
        gap = math.sqrt(sum(max(lo[i] - point[i], 0.0, point[i] - hi[i]) ** 2 for i in range(3)))
        if gap > STALE_LINK_METRES:
            self.warn("decoupler %s of part %s is %.2f m away from part %s; no cut"
                      % (key, record.local_id, gap, other.local_id))
            return False
        return True


def symmetry_groups(parts, by_local):
    """Unites the members of every SymmetryRef layer, and the layers of one SymmetryRef, into one group."""
    parent = list(range(len(parts)))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    def union(a, b):
        ra, rb = find(a), find(b)
        if ra != rb:
            parent[max(ra, rb)] = min(ra, rb)

    member = [False] * len(parts)
    for record in parts:
        ref = record.element.find("SymmetryRef")
        if ref is None:
            continue
        keys = [record.key]
        for layer in ref.findall("Layer"):
            for item in layer.findall("PartRef"):
                other = by_local.get((item.text or "").strip())
                if other is not None:
                    keys.append(other.key)
        if len(keys) < 2:
            continue
        for k in keys:
            member[k] = True
            union(keys[0], k)
    ids = {}
    out = []
    for record in parts:
        if not member[record.key]:
            out.append(-1)
            continue
        root = find(record.key)
        if root not in ids:
            ids[root] = len(ids)
        out.append(ids[root])
    return out


def build_input(vehicle_path, folders, warn):
    rows = load_templates(folders)
    meshes = load_meshes(folders)
    vehicle, parts = read_vehicle(vehicle_path)
    builder = Builder(rows, meshes, warn)
    by_local = {p.local_id: p for p in parts}
    templates = []
    for record in parts:
        template = builder.template(record.template_id)
        if template is None:
            warn("part %s: template %s is not in the content folders" % (record.local_id, record.template_id))
        templates.append(template)
    boxes = [builder.bounds(r, t) for r, t in zip(parts, templates)]
    groups = symmetry_groups(parts, by_local)
    out_parts = []
    cuts = []
    for record, template in zip(parts, templates):
        tags = builder.tags(record, template)
        name = (template or {}).get("displayName") or record.template_id
        out_parts.append({
            "key": record.key,
            "parent": record.parent.key if record.parent is not None else -1,
            "templateId": record.template_id,
            "name": name,
            "position": list(record.pose.position),
            "rotation": list(record.pose.rotation),
            "boundsMin": boxes[record.key][0],
            "boundsMax": boxes[record.key][1],
            "joint": builder.joint(record, template, tags),
            "tags": tags,
            "symmetry": groups[record.key],
        })
        cuts += builder.cuts(record, template, by_local, boxes)
    seen = set()
    out_cuts = []
    for (a, b, sequence) in cuts:
        edge = (min(a, b), max(a, b))
        if edge in seen:
            continue
        seen.add(edge)
        out_cuts.append({"a": a, "b": b, "sequence": sequence})
    return {"version": VERSION, "vehicle": vehicle, "source": "vehicle.xml", "parts": out_parts, "cuts": out_cuts}

#endregion


#region Output

def clean(value):
    if isinstance(value, float):
        value = round(value, 6)
        if value == 0.0:
            value = 0.0
        if value == int(value) and abs(value) < 1e15:
            return int(value)
        return value
    if isinstance(value, (list, tuple)):
        return [clean(v) for v in value]
    if isinstance(value, dict):
        return {k: clean(v) for k, v in value.items()}
    return value


def to_json(document):
    """One part and one cut per line, so that a fixture stays small and a diff stays readable."""
    document = clean(document)

    def compact(value):
        return json.dumps(value, separators=(", ", ": "), ensure_ascii=True)

    lines = ["{"]
    for field in ("version", "vehicle", "source"):
        lines.append("  %s: %s," % (compact(field), compact(document[field])))
    for field in ("parts", "cuts"):
        rows = document[field]
        comma = "," if field == "parts" else ""
        if not rows:
            lines.append("  %s: []%s" % (compact(field), comma))
            continue
        lines.append("  %s: [" % compact(field))
        for i, row in enumerate(rows):
            lines.append("    " + compact(row) + ("," if i + 1 < len(rows) else ""))
        lines.append("  ]" + comma)
    lines.append("}")
    return "\n".join(lines) + "\n"


def main(argv=None):
    parser = argparse.ArgumentParser(description="Writes the assembly input JSON of a KSA vehicle.xml.")
    parser.add_argument("vehicle", help="the vehicle.xml file")
    parser.add_argument("--content", action="append", default=[],
                        help="a content folder (game Content/Core, then each mod folder); repeat it")
    parser.add_argument("-o", "--output", help="the JSON file to write (default: stdout)")
    parser.add_argument("--vehicle-name", help="the vehicle name to write instead of the Id of the file")
    args = parser.parse_args(argv)
    if not args.content:
        parser.error("give at least one --content folder")
    for folder in args.content:
        if not os.path.isdir(folder):
            parser.error("not a folder: %s" % folder)

    def warn(message):
        print("warning: " + message, file=sys.stderr)

    try:
        document = build_input(args.vehicle, args.content, warn)
    except UsageError as error:
        print("error: %s" % error, file=sys.stderr)
        return 2
    if args.vehicle_name:
        document["vehicle"] = args.vehicle_name
    text = to_json(document)
    if args.output:
        with open(args.output, "w", encoding="ascii", newline="\n") as handle:
            handle.write(text)
    else:
        sys.stdout.write(text)
    return 0

#endregion


if __name__ == "__main__":
    sys.exit(main())
