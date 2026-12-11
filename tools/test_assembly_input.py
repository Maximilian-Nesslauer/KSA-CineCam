"""Tests for assembly_input.py. Run with: python -I tools/test_assembly_input.py"""

import importlib.util
import json
import math
import os
import struct
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
SPEC = importlib.util.spec_from_file_location("assembly_input", os.path.join(HERE, "assembly_input.py"))
tool = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(tool)


def write_glb(path, meshes):
    """Writes a GLB file with only a JSON chunk: one mesh per (name, min, max), one POSITION accessor each."""
    document = {"asset": {"version": "2.0"}, "meshes": [], "accessors": []}
    for i, (name, lo, hi) in enumerate(meshes):
        document["accessors"].append({"componentType": 5126, "count": 8, "type": "VEC3", "min": lo, "max": hi})
        document["meshes"].append({"name": name, "primitives": [{"attributes": {"POSITION": i}}]})
    data = json.dumps(document).encode("utf-8")
    data += b" " * ((4 - len(data) % 4) % 4)
    with open(path, "wb") as handle:
        handle.write(struct.pack("<4sII", b"glTF", 2, 12 + 8 + len(data)))
        handle.write(struct.pack("<II", len(data), 0x4E4F534A))
        handle.write(data)


ASSETS = """<?xml version="1.0" encoding="utf-8"?>
<Assets>
  <MeshAtlas Id="Test_MeshAtlas" Path="Meshes/Test_MeshAtlas.glb" />
  <SubPart Id="Test_Subpart_Can">
    <Components>
      <PartModel Key="Can"><Mesh Ref="Test_Can" /></PartModel>
      <MeshView><Mesh Ref="Test_Can_VM" /></MeshView>
    </Components>
  </SubPart>
  <Part Id="Test_Prefab_Tank">
    <SubParts>
      <SubPart Key="Can1" Ref="Test_Subpart_Can" />
      <SubPart Key="Can2" Ref="Test_Subpart_Can"><Transform><Position X="2" /></Transform></SubPart>
    </SubParts>
    <Connectors>
      <Connector Key="_top"><Transform><Position X="3" /></Transform></Connector>
      <Connector Key="_bottom"><Transform><Position X="-1" /></Transform></Connector>
    </Connectors>
  </Part>
  <Part Id="Test_Prefab_Ring">
    <SubParts><SubPart Key="Can1" Ref="Test_Subpart_Can" /></SubParts>
    <Connectors>
      <Connector Key="_top"><Transform><Position X="1" /></Transform></Connector>
      <Connector Key="_bottom"><Transform><Position X="-1" /></Transform></Connector>
    </Connectors>
  </Part>
  <Part Id="Test_Prefab_LegA">
    <Connectors><Connector Key="_mount"><Flags>ToSurface</Flags></Connector></Connectors>
  </Part>
</Assets>
"""

GAMEDATA = """<?xml version="1.0" encoding="utf-8"?>
<Assets>
  <Part Id="Test_Prefab_Tank" Modify="Patch" DisplayName="Test Tank">
    <Components Modify="Extend"><Tank /></Components>
  </Part>
  <Part Id="Test_Prefab_Ring" Modify="Patch">
    <Components Modify="Extend">
      <Decoupler Force="10"><Connector KeyRef="_bottom" /></Decoupler>
    </Components>
    <RocketEngineControllers Modify="Extend"><RocketEngineController Key="x" /></RocketEngineControllers>
  </Part>
</Assets>
"""


def vehicle(enabled="true", up_index=0, down_index=1, legs=True):
    leg_parts = ""
    if legs:
        leg_parts = """
      <PartRef InstanceOf="Test_Prefab_LegA" LocalInstanceId="20">
        <Transform><Position X="1" Y="1" Z="0" /></Transform>
        <SymmetryRef><Layer BaseLocalInstanceId="1" Order="2"><PartRef>20</PartRef><PartRef>21</PartRef></Layer></SymmetryRef>
      </PartRef>
      <PartRef InstanceOf="Test_Prefab_LegA" LocalInstanceId="21">
        <Transform><Position X="1" Y="-1" Z="0" /><Rotation X="3.1416" /></Transform>
      </PartRef>"""
    return """<?xml version="1.0" encoding="utf-8"?>
<VehicleSaveData Id="Test Vehicle">
  <RootPartRef InstanceOf="Test_Prefab_Tank" LocalInstanceId="1">
    <Transform><Position X="0" Y="0" Z="0" /></Transform>
    <PartConnectorRef Index="1" ConnectedLocalInstanceId="10" />
    <PartRef InstanceOf="Test_Prefab_Ring" LocalInstanceId="10">
      <Transform><Position X="-2" Y="0" Z="0" /></Transform>
      <PartConnectorRef Index="%d" ConnectedLocalInstanceId="1" />
      <PartConnectorRef Index="%d" ConnectedLocalInstanceId="11" />
      <DecouplerData InstanceOf="Decoupler" LocalInstanceId="12" Enabled="%s" Sequence="2" />
      <PartRef InstanceOf="Test_Prefab_Tank" LocalInstanceId="11">
        <Transform><Position X="-6" Y="0" Z="0" /></Transform>
        <PartConnectorRef Index="0" ConnectedLocalInstanceId="10" />
      </PartRef>
    </PartRef>%s
  </RootPartRef>
</VehicleSaveData>
""" % (up_index, down_index, enabled, leg_parts)


class MathsTests(unittest.TestCase):
    def test_euler_matches_the_game(self):
        # Reference values from the formula of QuaternionEx.CreateFromXyzRadians in KSA 2026.11.25.5949.
        q = tool.quat_from_xyz(0.3, -1.2, 2.0)
        expected = (0.536434113891190, -0.197867756264586, 0.732287762865607, 0.369920835912059)
        for a, b in zip(q, expected):
            self.assertAlmostEqual(a, b, places=12)

    def test_euler_order_is_x_then_y_then_z(self):
        def axis(ax, angle):
            s = math.sin(angle / 2.0)
            return (ax[0] * s, ax[1] * s, ax[2] * s, math.cos(angle / 2.0))

        composed = tool.quat_mul(axis((0, 0, 1), -1.3), tool.quat_mul(axis((0, 1, 0), 0.9), axis((1, 0, 0), 0.4)))
        for a, b in zip(tool.quat_from_xyz(0.4, 0.9, -1.3), composed):
            self.assertAlmostEqual(a, b, places=12)
        x = tool.quat_rotate(tool.quat_from_xyz(0, 0, math.pi / 2), (1, 0, 0))
        self.assertAlmostEqual(x[1], 1.0, places=12)

    def test_pose_scales_rotates_then_moves(self):
        pose = tool.Pose((1, 0, 0), tool.quat_from_xyz(0, 0, math.pi / 2), (2, 1, 1))
        p = pose.apply((1, 0, 0))
        self.assertAlmostEqual(p[0], 1.0, places=9)
        self.assertAlmostEqual(p[1], 2.0, places=9)


class VehicleTests(unittest.TestCase):
    def build(self, **kwargs):
        folder = tempfile.mkdtemp()
        self.addCleanup(lambda: __import__("shutil").rmtree(folder, ignore_errors=True))
        os.makedirs(os.path.join(folder, "Meshes"))
        write_glb(os.path.join(folder, "Meshes", "Test_MeshAtlas.glb"),
                  [("Test_Can_VM", [-1, -0.5, -0.5], [1, 0.5, 0.5]), ("Test_Can", [-2, -2, -2], [2, 2, 2])])
        with open(os.path.join(folder, "TestAssets.xml"), "w", encoding="utf-8") as handle:
            handle.write(ASSETS)
        with open(os.path.join(folder, "TestGameData.xml"), "w", encoding="utf-8") as handle:
            handle.write(GAMEDATA)
        path = os.path.join(folder, "vehicle.xml")
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(vehicle(**kwargs))
        warnings = []
        document = tool.build_input(path, [folder], warnings.append)
        return document, warnings

    def test_parts_bounds_tags_and_cut(self):
        document, warnings = self.build()
        parts = document["parts"]
        self.assertEqual([p["key"] for p in parts], [0, 1, 2, 3, 4])
        self.assertEqual([p["parent"] for p in parts], [-1, 0, 1, 0, 0])
        self.assertEqual(document["vehicle"], "Test Vehicle")
        tank = parts[0]
        self.assertEqual(tank["name"], "Test Tank")
        self.assertEqual(tank["tags"], ["tank"])
        self.assertEqual(tank["joint"], "none")
        # Two cans, one at 0 and one at X = 2, from the MeshView mesh and not the larger PartModel mesh.
        self.assertEqual(tank["boundsMin"], [-1.0, -0.5, -0.5])
        self.assertEqual(tank["boundsMax"], [3.0, 0.5, 0.5])
        self.assertEqual(parts[1]["tags"], ["engine", "decoupler"])
        self.assertEqual(parts[1]["joint"], "stack")
        self.assertEqual(document["cuts"], [{"a": 1, "b": 2, "sequence": 2}])
        self.assertEqual(parts[3]["tags"], ["leg"])
        self.assertEqual(parts[3]["joint"], "surface")
        self.assertEqual(parts[3]["symmetry"], parts[4]["symmetry"])
        self.assertGreaterEqual(parts[3]["symmetry"], 0)
        self.assertEqual(parts[0]["symmetry"], -1)
        self.assertTrue(any("0.5 m cube" in w for w in warnings), warnings)
        self.assertEqual(parts[3]["boundsMax"][0] - parts[3]["boundsMin"][0], 0.5)

    def test_a_disabled_decoupler_cuts_nothing(self):
        document, _ = self.build(enabled="false")
        self.assertEqual(document["cuts"], [])

    def test_a_stale_link_cuts_nothing(self):
        # Swapped indices put the bottom connector of the ring, which holds the decoupler, on the tank above,
        # 2 m away from the connector of that tank.
        document, warnings = self.build(up_index=1, down_index=0)
        self.assertEqual(document["cuts"], [])
        self.assertTrue(any("stale" in w for w in warnings), warnings)

    def test_json_has_one_line_per_part_and_rounds(self):
        document, _ = self.build(legs=False)
        document["parts"][0]["position"] = [0.1234567891, -0.0000001, 2.0]
        text = tool.to_json(document)
        self.assertTrue(text.isascii())
        lines = text.splitlines()
        self.assertEqual(sum(1 for line in lines if line.strip().startswith('{"key"')), 3)
        back = json.loads(text)
        self.assertEqual(back["parts"][0]["position"], [0.123457, 0, 2])
        self.assertEqual(back["cuts"][0]["sequence"], 2)

    def test_empty_cuts_are_written_as_an_empty_list(self):
        document, _ = self.build(enabled="false", legs=False)
        self.assertIn('"cuts": []', tool.to_json(document))


if __name__ == "__main__":
    unittest.main()
