"""Hostile and broken campaign files: refused with a plain message, never a traceback, and with the simulator's rules.
Run from cloud/:  python -m unittest discover -s tests -v"""

import copy
import io
import json
import os
import re
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout

from vacuumctl import __main__ as cli
from vacuumctl import campaign as c
from vacuumctl import floorplans, schema

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPTS = os.path.join(HERE, "..", "..", "Robot vacuum simulator", "Assets", "Scripts")

BOX = {"name": "Box", "floor": "Hardwood", "outline": [{"x": 0, "y": 0}, {"x": 4, "y": 0}, {"x": 4, "y": 3}, {"x": 0, "y": 3}]}


def job(**extra):
    data = {"schemaVersion": 1, "campaignName": "edge",
            "floorPlans": [{"name": "Plan", "rooms": [copy.deepcopy(BOX)], "robotSpawn": {"x": 1, "y": 1}}],
            "sweep": {"algorithms": ["RandomBounce"], "seedStart": 1, "seedCount": 2}}
    data.update(extra)
    return data


def prepare(data=None, raw=None):
    """c.prepare on a temporary file holding data (as JSON) or raw bytes."""
    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "job.json")
        with open(path, "wb") as handle:
            handle.write(raw if raw is not None else json.dumps(data).encode("utf-8"))
        return c.prepare(path)


def refused(data=None, raw=None):
    with unittest.TestCase().assertRaises(c.CampaignError) as caught:
        prepare(data, raw)
    return caught.exception.errors


def mentions(errors, *parts):
    return any(all(p in e for p in parts) for e in errors)


class ShapeTests(unittest.TestCase):
    def test_misspelled_field_is_refused_with_a_hint(self):
        errors = refused(job(configuraton=[{}]))
        self.assertTrue(mentions(errors, "configuraton", '"configurations"'), errors)
        self.assertTrue(mentions(refused(job(CampaignId="x")), "case-sensitive"))
        self.assertTrue(mentions(refused(job(configurations=[{"sensing": {"slamm": True}}])), "sensing.slamm", '"slam"'))

    def test_notes_are_allowed(self):
        prepare(job(_comment="hi", configurations=[{"_why": "baseline"}]))

    def test_wrong_types_and_nulls_are_refused(self):
        self.assertTrue(mentions(refused(job(configurations=[{"sensing": {"slam": "yes"}}])), "true or false"))
        self.assertTrue(mentions(refused(job(configurations=[{"sensing": {"lidarRayCount": 10.5}}])), "whole number"))
        self.assertTrue(mentions(refused(job(configurations=[None])), "configurations[0]", "null"))
        self.assertTrue(mentions(refused(job(runs=[None])), "runs[0]", "null"))
        self.assertTrue(mentions(refused(job(floorPlans="plans")), "floorPlans", "list"))
        prepare(job(description=None))

    def test_furniture_kind_must_exist(self):
        data = job()
        data["floorPlans"][0]["obstacles"] = [{"name": "X", "kind": 99, "center": {"x": 2, "y": 1}, "size": {"x": 1, "y": 1}}]
        self.assertTrue(mentions(refused(data), "kind", "99", "Sofa"))

    def test_garbage_files_give_messages_not_tracebacks(self):
        for raw in (b"", b"   \n", b"lorem ipsum", bytes(range(256)), b"{ // c\n}", b'{"a": 1', b"{} extra", b"[1, 2]",
                    b"null", b"42", b"[" * 5000, b'{"campaignName": NaN}', b'{"a": 1, "a": 2}'):
            with self.subTest(raw=raw[:20]):
                self.assertTrue(refused(raw=raw))

    def test_utf16_files_are_read_like_the_simulator_does(self):
        prepare(raw=json.dumps(job()).encode("utf-16"))

    def test_missing_file_is_a_message(self):
        with self.assertRaises(c.CampaignError) as caught:
            c.prepare(os.path.join(HERE, "no-such-file.json"))
        self.assertIn("not found", caught.exception.errors[0])

    def test_validate_command_never_shows_a_traceback(self):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "job.json")
            for raw in (b"", b"[" * 5000, json.dumps(job(configurations=[None])).encode(), "{\"campaignName\": \"Ünï 房间\"".encode()):
                with open(path, "wb") as handle:
                    handle.write(raw)
                out, err = io.StringIO(), io.StringIO()
                with redirect_stdout(out), redirect_stderr(err):
                    code = cli.main(["validate", path])
                self.assertEqual(code, 2)
                self.assertNotIn("Traceback", err.getvalue())


class SeedTests(unittest.TestCase):
    def test_bad_seed_ranges_are_refused(self):
        self.assertTrue(mentions(refused(job(sweep={"seedCount": 0})), "seedCount"))
        self.assertTrue(mentions(refused(job(sweep={"seedCount": -3})), "seedCount"))
        self.assertTrue(mentions(refused(job(sweep={"seedStart": 2147483647, "seedCount": 3})), "largest seed"))
        self.assertEqual(len(prepare(job(sweep={"seedCount": 0, "seeds": [4, 9]}))["runs"]), 2)


class FloorPlanTests(unittest.TestCase):
    def plan(self, **changes):
        data = job()
        data["floorPlans"][0].update(changes)
        return data

    def test_impossible_plans_are_refused(self):
        bow = {"name": "Bow", "outline": [{"x": 0, "y": 0}, {"x": 4, "y": 3}, {"x": 4, "y": 0}, {"x": 0, "y": 3}]}
        line = {"name": "Line", "outline": [{"x": 0, "y": 0}, {"x": 1, "y": 0}, {"x": 2, "y": 0}]}
        stub = {"name": "Stub", "outline": [{"x": 0, "y": 0}, {"x": 1, "y": 0}]}
        far = copy.deepcopy(BOX)
        far["outline"][1]["x"] = 40000
        self.assertTrue(mentions(refused(self.plan(rooms=[bow])), "Bow", "crosses"))
        self.assertTrue(mentions(refused(self.plan(rooms=[line])), "Line", "no area"))
        self.assertTrue(mentions(refused(self.plan(rooms=[copy.deepcopy(BOX), stub])), "Stub", "at least 3"))
        self.assertTrue(mentions(refused(self.plan(rooms=[far])), "too far"))
        self.assertTrue(mentions(refused(self.plan(wallThickness=-1)), "wallThickness"))
        self.assertTrue(mentions(refused(self.plan(doorways=[{"roomA": 0, "roomB": -5, "center": {"x": 4, "y": 1}}])), "roomB", "-5"))
        self.assertTrue(mentions(refused(self.plan(doorways=[{"roomA": 0, "roomB": -1, "center": {"x": 4, "y": 1}, "width": -2}])), "width"))
        self.assertTrue(mentions(refused(self.plan(obstacles=[{"name": "Neg", "kind": 5, "center": {"x": 2, "y": 1},
                                                               "size": {"x": -2, "y": 1}}])), "Neg", "size"))

    def test_repeated_corners_are_fine(self):
        room = copy.deepcopy(BOX)
        room["outline"] = [{"x": 0, "y": 0}] * 3 + room["outline"]
        prepare(self.plan(rooms=[room]))

    def test_big_plans_warn_but_pass(self):
        hall = {"name": "Hall", "outline": [{"x": 0, "y": 0}, {"x": 500, "y": 0}, {"x": 500, "y": 500}, {"x": 0, "y": 500}]}
        prepared = prepare(self.plan(rooms=[hall]))
        self.assertTrue(any("million grid cells" in w for w in c.warnings(prepared)))
        self.assertEqual(c.warnings(prepare(job())), [])

    def test_is_simple_matches_known_shapes(self):
        square = [(0, 0), (1, 0), (1, 1), (0, 1)]
        self.assertTrue(floorplans.is_simple(square))
        self.assertFalse(floorplans.is_simple([(0, 0), (1, 1), (1, 0), (0, 1)]))


class SimulatorParityTests(unittest.TestCase):
    """schema.TYPES must list exactly the fields the C# classes serialise, or one side refuses what the other accepts."""

    CLASSES = {
        "HeadlessJob": "Headless/HeadlessJob.cs", "FloorTypeSpec": "Headless/HeadlessJob.cs",
        "RunConfiguration": "Headless/HeadlessJob.cs", "VacuumSpec": "Headless/HeadlessJob.cs",
        "BatterySpec": "Headless/HeadlessJob.cs", "SimulationSpec": "Headless/HeadlessJob.cs",
        "SensingSpec": "Headless/HeadlessJob.cs", "AlgorithmSourceFile": "Headless/HeadlessJob.cs",
        "SweepSpec": "Headless/HeadlessJob.cs", "RunSpec": "Headless/HeadlessJob.cs", "ExecutionSpec": "Headless/HeadlessJob.cs",
        "LevelSnapshot": "Level/LevelSnapshot.cs", "Room": "Level/LevelData.cs", "WallStroke": "Level/LevelData.cs",
        "Doorway": "Level/LevelData.cs", "Obstacle": "Level/Obstacle.cs", "FloorEffort": "LevelEditor/SimConfig.cs",
    }

    @staticmethod
    def fields(source, name):
        start = re.search(r"\bclass\s+" + name + r"\b[^{]*\{", source)
        assert start, name
        depth, i = 1, start.end()
        while depth:
            depth += {"{": 1, "}": -1}.get(source[i], 0)
            i += 1
        body = source[start.end():i - 1]
        # Only the class's own top-level members: drop nested blocks (methods, nested classes).
        flat, depth = [], 0
        for ch in body:
            if ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
            elif depth == 0:
                flat.append(ch)
        found = set()
        for statement in "".join(flat).split(";"):
            statement = re.sub(r"\[[^\]]*\]", " ", statement)          # attributes
            statement = re.sub(r"//[^\n]*|///[^\n]*", " ", statement)  # comments
            if "=>" in statement:
                continue  # a property
            declaration = statement.split("=", 1)[0].strip()  # drop the initialiser, which may call a constructor
            m = re.search(r"\bpublic\s+(?!const\b|static\b|readonly\b)([\w.<>\[\], ]+?)\s+(\w+)$", declaration, re.S)
            if m and "(" not in declaration:
                found.add(m.group(2))
        return found

    def test_field_lists_match_the_csharp_classes(self):
        for name, path in self.CLASSES.items():
            with self.subTest(cls=name):
                with open(os.path.join(SCRIPTS, path), encoding="utf-8-sig") as handle:
                    source = handle.read()
                # [NonSerialized] fields are written on their own line before the field.
                source = re.sub(r"\[NonSerialized\][^;]*;", ";", source)
                self.assertEqual(self.fields(source, name), set(schema.TYPES[name]))

    def test_obstacle_kinds_match_the_enum(self):
        with open(os.path.join(SCRIPTS, "Level", "Obstacle.cs"), encoding="utf-8-sig") as handle:
            text = re.search(r"enum ObstacleKind\s*\{([^}]*)\}", handle.read()).group(1)
        kinds, value = {}, -1
        for part in text.split(","):
            name, _, number = part.strip().partition("=")
            value = int(number) if number.strip() else value + 1
            kinds[value] = name.strip()
        self.assertEqual(kinds, schema.OBSTACLE_KINDS)

    def test_limits_match_floor_plan_checks(self):
        with open(os.path.join(SCRIPTS, "Headless", "FloorPlanChecks.cs"), encoding="utf-8-sig") as handle:
            source = handle.read()
        for cs, py in (("MaxCoordinate", floorplans.MAX_COORDINATE), ("MinWallThickness", floorplans.MIN_WALL_THICKNESS),
                       ("MinDoorwayWidth", floorplans.MIN_DOORWAY_WIDTH), ("MaxAngle", floorplans.MAX_ANGLE),
                       ("MaxCornersToCheck", floorplans.MAX_CORNERS_TO_CHECK), ("WarnGridCells", floorplans.WARN_GRID_CELLS),
                       ("WarnCornersPerRoom", floorplans.WARN_CORNERS_PER_ROOM), ("WarnRooms", floorplans.WARN_ROOMS)):
            with self.subTest(limit=cs):
                m = re.search(r"\b" + cs + r"\s*=\s*([\d_.]+)f?;", source)
                self.assertIsNotNone(m, cs)
                self.assertEqual(float(m.group(1).replace("_", "")), float(py))


if __name__ == "__main__":
    unittest.main()
