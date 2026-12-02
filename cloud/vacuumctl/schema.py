"""Strict shape check of a job, field by field, the way the simulator's JobSchema reads it.

The simulator refuses a field it doesn't know (with a "did you mean" hint), a value of the wrong type, null where an
object or list belongs, null entries in a list, whole numbers out of range and furniture kinds that don't exist. Field
names starting with "_" are notes and are allowed anywhere. This module makes the same checks, so `vacuumctl validate`
refuses what a node would refuse before anything is uploaded. The field lists mirror the C# classes in
HeadlessJob.cs, LevelSnapshot.cs, LevelData.cs and Obstacle.cs; tests/test_campaign.py checks they still match.
"""

INT32 = (-2147483648, 2147483647)
FLOAT_MAX = 3.4028234663852886e38
MAX_DEPTH = 64

# Obstacle.cs: enum ObstacleKind
OBSTACLE_KINDS = {0: "Sofa", 1: "Bed", 2: "Table", 3: "Chair", 4: "Cabinet", 5: "Box", 6: "Cat", 7: "Counter", 8: "Stairs"}

# Each object type: field -> type. A type is "int", "float", "bool", "str", "kind" (an obstacle kind), the name of
# another object type, or ["<type>"] for a list of it.
TYPES = {
    "HeadlessJob": {
        "schemaVersion": "int", "campaignId": "str", "campaignName": "str", "description": "str",
        "floorTypes": ["FloorTypeSpec"], "floorPlans": ["LevelSnapshot"], "configurations": ["RunConfiguration"],
        "sweep": "SweepSpec", "runs": ["RunSpec"], "execution": "ExecutionSpec", "algorithmSources": ["AlgorithmSourceFile"],
    },
    "FloorTypeSpec": {
        "name": "str", "speedMultiplier": "float", "energyCostMultiplier": "float", "cleaningEffort": "float",
        "soilingRate": "float", "stepHeight": "float",
    },
    "RunConfiguration": {
        "name": "str", "vacuum": "VacuumSpec", "battery": "BatterySpec", "simulation": "SimulationSpec",
        "sensing": "SensingSpec", "floorEfforts": ["FloorEffort"],
    },
    "VacuumSpec": {"driveSpeed": "float", "reverseSpeed": "float", "turnSpeed": "float", "vacuumPower": "float", "shape": "str"},
    "BatterySpec": {
        "capacity": "float", "distanceEnergyPerMeter": "float", "turnEnergyPerDegree": "float",
        "operatingEnergyPerSecond": "float", "stalledEnergyPerSecond": "float",
    },
    "SimulationSpec": {
        "cellSizeMeters": "float", "targetMaxClean": "float", "maxSimulatedSeconds": "float", "telemetryInterval": "float",
        "heatmapMode": "str", "logAlgorithmDecisions": "bool",
    },
    "SensingSpec": {
        "slam": "bool", "noiseScale": "float", "lidarEnabled": "bool", "lidarRangeMeters": "float",
        "lidarHalfAngleDegrees": "float", "lidarRayCount": "int", "floorSensorEnabled": "bool",
        "slamCorrectionQuality": "str", "slamLoopClosure": "bool",
    },
    "FloorEffort": {"floor": "str", "effort": "float"},
    "AlgorithmSourceFile": {"path": "str", "source": "str"},
    "SweepSpec": {
        "algorithms": ["str"], "seedStart": "int", "seedCount": "int", "seeds": ["int"], "floorPlans": ["str"],
        "configurations": ["str"],
    },
    "RunSpec": {"runIndex": "int", "floorPlan": "int", "configuration": "int", "algorithm": "str", "seed": "int"},
    "ExecutionSpec": {
        "shardCount": "int", "reportEveryNRuns": "int", "saveExternalModel": "bool", "saveHeatmapImages": "bool",
        "maxRealSecondsPerRun": "float",
    },
    "LevelSnapshot": {
        "version": "int", "id": "str", "name": "str", "rooms": ["Room"], "doorways": ["Doorway"],
        "wallStrokes": ["WallStroke"], "obstacles": ["Obstacle"], "wallThickness": "float", "wallColor": "Color",
        "robotSpawn": "Vector2",
    },
    "Room": {"name": "str", "outline": ["Vector2"], "floorIndex": "int", "floor": "str", "rotation": "float", "wallEdges": ["bool"]},
    "WallStroke": {"a": "Vector2", "b": "Vector2"},
    "Doorway": {"roomA": "int", "roomB": "int", "center": "Vector2", "width": "float"},
    "Obstacle": {"name": "str", "kind": "kind", "center": "Vector2", "size": "Vector2", "rotation": "float", "blocksVacuum": "bool"},
    "Vector2": {"x": "float", "y": "float"},
    "Color": {"r": "float", "g": "float", "b": "float", "a": "float"},
}

_EXPECTED = {"int": "a whole number", "float": "a number", "bool": "true or false", "kind": "a furniture kind"}


def check(job, max_errors=40):
    """Every shape problem with a job (a parsed JSON value), as readable sentences. Empty list = it reads cleanly."""
    errors = []
    if not isinstance(job, dict):
        return [f"The file must be one JSON object ({{ ... }}), not {_describe(job)}."]
    _check(job, "HeadlessJob", "", errors, False, 0)
    if len(errors) > max_errors:
        errors = errors[:max_errors] + [f"... and {len(errors) - max_errors} more problem(s) like these."]
    return errors


def _check(value, kind, path, errors, list_entry, depth):
    at = path or "The job"
    if depth > MAX_DEPTH:
        errors.append(f"{at}: nested more than {MAX_DEPTH} levels deep.")
        return

    if value is None:
        if kind == "str":
            return
        if list_entry:
            errors.append(f"{at} is null. Remove it, or give a value.")
        elif isinstance(kind, list):
            errors.append(f"{at} is null. Give a list ([]), or leave the field out to use the default.")
        elif kind in TYPES:
            errors.append(f"{at} is null. Give an object ({{ ... }}), or leave the field out to use the defaults.")
        else:
            errors.append(f"{at} is null. Give {_EXPECTED[kind]}, or leave the field out to use the default.")
        return

    if kind == "str":
        if not isinstance(value, str):
            errors.append(f"{at} should be text in quotes, not {_describe(value)}.")
    elif kind == "bool":
        if not isinstance(value, bool):
            errors.append(f"{at} should be true or false, not {_describe(value)}.")
    elif kind == "kind":
        if not _whole(value) or int(value) not in OBSTACLE_KINDS:
            choices = ", ".join(f"{k} ({v})" for k, v in OBSTACLE_KINDS.items())
            errors.append(f"{at} = {_show(value)} is not one of {choices}.")
    elif kind == "int":
        if not _number(value):
            errors.append(f"{at} should be a whole number, not {_describe(value)}.")
        elif not _whole(value):
            errors.append(f"{at} = {value} should be a whole number.")
        elif not INT32[0] <= value <= INT32[1]:
            errors.append(f"{at} = {value} is outside {INT32[0]}-{INT32[1]}.")
    elif kind == "float":
        if not _number(value):
            errors.append(f"{at} should be a number, not {_describe(value)}.")
        elif abs(value) > FLOAT_MAX:
            errors.append(f"{at} = {value} is too large.")
    elif isinstance(kind, list):
        if not isinstance(value, list):
            errors.append(f"{at} should be a list ([ ... ]), not {_describe(value)}.")
            return
        for i, item in enumerate(value):
            _check(item, kind[0], f"{path}[{i}]", errors, True, depth + 1)
    else:
        if not isinstance(value, dict):
            errors.append(f"{at} should be an object ({{ ... }}), not {_describe(value)}.")
            return
        fields = TYPES[kind]
        for key, item in value.items():
            child = f"{path}.{key}" if path else key
            if key.startswith("_"):
                continue  # a note
            if key not in fields:
                errors.append(_unknown(child, key, fields))
                continue
            _check(item, fields[key], child, errors, False, depth + 1)


def _unknown(path, name, fields):
    for candidate in fields:
        if candidate.lower() == name.lower():
            return f'{path}: unknown field. Did you mean "{candidate}"? Field names are case-sensitive.'
    best = min(fields, key=lambda candidate: _distance(name.lower(), candidate.lower()))
    allowed = max(1, min(3, len(name) // 3))
    if _distance(name.lower(), best.lower()) <= allowed:
        hint = f' Did you mean "{best}"?'
    else:
        hint = f" Known fields here: {', '.join(fields)}."
    return f"{path}: unknown field.{hint} (Names starting with _ are allowed, for notes.)"


def _distance(a, b):
    previous = list(range(len(b) + 1))
    for i, ca in enumerate(a, 1):
        current = [i]
        for j, cb in enumerate(b, 1):
            current.append(min(current[j - 1] + 1, previous[j] + 1, previous[j - 1] + (ca != cb)))
        previous = current
    return previous[-1]


def _number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and value == value


def _whole(value):
    return _number(value) and abs(value) <= 9007199254740991 and float(value).is_integer()


def _describe(value):
    if value is None:
        return "null"
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, str):
        text = value if len(value) <= 40 else value[:37] + "..."
        return f'the text "{text}"'
    if isinstance(value, (int, float)):
        return f"the number {value}"
    if isinstance(value, list):
        return "a list"
    if isinstance(value, dict):
        return "an object"
    return "that"


def _show(value):
    return str(value) if _number(value) else _describe(value)
