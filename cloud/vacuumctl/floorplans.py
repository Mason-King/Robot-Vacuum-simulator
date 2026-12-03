"""Floor plan checks beyond "has a room", the same ones the simulator makes (Headless/FloorPlanChecks.cs).

refusals(): plans that can't mean anything - a self-crossing or zero-area room, a size below the simulator's minimum, a
doorway to a room that doesn't exist, coordinates too far out for the simulator's precision. The job is refused.

warnings(): plans that will run but may run out of memory or take very long, and rooms smaller than the vacuum. The job
still runs. (The simulator adds a few more warnings it needs the built level for: overlapping rooms, where the vacuum
starts.)
"""

import math

MAX_COORDINATE = 10000.0
MIN_WALL_THICKNESS = 0.01
MIN_DOORWAY_WIDTH = 0.05
MIN_OBSTACLE_SIZE = 0.1
MAX_ANGLE = 100000.0
MAX_CORNERS_TO_CHECK = 5000

WARN_GRID_CELLS = 40_000_000
WARN_CORNERS_PER_ROOM = 2000
WARN_ROOMS = 100
VACUUM_RADIUS = 0.17
DEFAULT_CELL_SIZE = 0.0508


def _xy(point):
    point = point or {}
    return float(point.get("x", 0.0)), float(point.get("y", 0.0))


def _far(errors, what, point):
    x, y = _xy(point)
    if abs(x) <= MAX_COORDINATE and abs(y) <= MAX_COORDINATE:
        return False
    errors.append(f"{what} ({x:g}, {y:g}) is too far from 0,0. Keep the floor plan within {MAX_COORDINATE:.0f} m of the origin: "
                  "further out the simulator can't place things precisely enough.")
    return True


def _angle(errors, what, degrees):
    if degrees is not None and abs(degrees) > MAX_ANGLE:
        errors.append(f"{what} = {degrees:g} degrees is not a usable angle; give one between -360 and 360.")


def _area(points):
    total = 0.0
    for i, (x1, y1) in enumerate(points):
        x2, y2 = points[(i + 1) % len(points)]
        total += x1 * y2 - x2 * y1
    return abs(total) / 2


def _cross(ax, ay, bx, by):
    return ax * by - ay * bx


def _on_segment(a, b, p, tol):
    return (min(a[0], b[0]) - tol <= p[0] <= max(a[0], b[0]) + tol and
            min(a[1], b[1]) - tol <= p[1] <= max(a[1], b[1]) + tol)


def _segments_touch(a, b, c, d, tol=1e-6):
    ab_c = _cross(b[0] - a[0], b[1] - a[1], c[0] - a[0], c[1] - a[1])
    ab_d = _cross(b[0] - a[0], b[1] - a[1], d[0] - a[0], d[1] - a[1])
    cd_a = _cross(d[0] - c[0], d[1] - c[1], a[0] - c[0], a[1] - c[1])
    cd_b = _cross(d[0] - c[0], d[1] - c[1], b[0] - c[0], b[1] - c[1])
    if ((ab_c > tol and ab_d < -tol) or (ab_c < -tol and ab_d > tol)) and \
       ((cd_a > tol and cd_b < -tol) or (cd_a < -tol and cd_b > tol)):
        return True
    return (abs(ab_c) <= tol and _on_segment(a, b, c, tol) or abs(ab_d) <= tol and _on_segment(a, b, d, tol) or
            abs(cd_a) <= tol and _on_segment(c, d, a, tol) or abs(cd_b) <= tol and _on_segment(c, d, b, tol))


def is_simple(points):
    """Poly2D.IsSimple: has area, and no side crosses, touches or doubles back over another."""
    n = len(points)
    if n < 3 or _area(points) <= 1e-6:
        return False
    for i in range(n):
        px, py = points[i - 1][0] - points[i][0], points[i - 1][1] - points[i][1]
        nx, ny = points[(i + 1) % n][0] - points[i][0], points[(i + 1) % n][1] - points[i][1]
        if px * px + py * py <= 1e-12 or nx * nx + ny * ny <= 1e-12:
            return False
        if abs(_cross(px, py, nx, ny)) <= 1e-6 and px * nx + py * ny > 0:
            return False
    for i in range(n):
        a1, a2 = points[i], points[(i + 1) % n]
        for j in range(i + 1, n):
            if (j + 1) % n == i or (i + 1) % n == j:
                continue
            if _segments_touch(a1, a2, points[j], points[(j + 1) % n]):
                return False
    return True


def _all_on_one_line(points):
    ox, oy = points[0]
    fx, fy = max(points, key=lambda p: (p[0] - ox) ** 2 + (p[1] - oy) ** 2)
    length = math.hypot(fx - ox, fy - oy)
    if length <= 1e-6:
        return True
    return all(abs(_cross(fx - ox, fy - oy, x - ox, y - oy)) <= 1e-6 * length for x, y in points)


def _without_repeats(points):
    corners = []
    for p in points:
        if not corners or (p[0] - corners[-1][0]) ** 2 + (p[1] - corners[-1][1]) ** 2 > 1e-12:
            corners.append(p)
    while len(corners) > 1 and (corners[0][0] - corners[-1][0]) ** 2 + (corners[0][1] - corners[-1][1]) ** 2 <= 1e-12:
        corners.pop()
    return corners


def refusals(plans):
    """Every reason the floor plans can't be run. Expects the shape check (schema.check) to have passed."""
    errors = []
    for i, plan in enumerate(plans or []):
        if not isinstance(plan, dict):
            continue
        at = f'floorPlans[{i}] "{plan.get("name") or "Untitled floor plan"}"'
        rooms = plan.get("rooms") or []
        for r, room in enumerate(rooms):
            if not isinstance(room, dict):
                continue
            room_at = f'{at} room "{room.get("name", "Room")}" (rooms[{r}])'
            outline = [_xy(p) for p in room.get("outline") or []]
            if any(_far(errors, f"{room_at} corner {p}", {"x": x, "y": y}) for p, (x, y) in enumerate(outline)):
                continue
            if len(outline) < 3:
                errors.append(f"{room_at} has {len(outline)} corner(s); a room needs at least 3.")
                continue
            _angle(errors, f"{room_at}.rotation", room.get("rotation"))
            corners = _without_repeats(outline)
            if len(corners) < 3 or _all_on_one_line(corners):
                errors.append(f"{room_at} encloses no area: its corners are all on one line or on top of each other.")
            elif _area(corners) <= 1e-6 or (len(corners) <= MAX_CORNERS_TO_CHECK and not is_simple(corners)):
                errors.append(f"{room_at}: the outline crosses or touches itself, or doubles back on itself. "
                              "Sides may only meet at the corners they share.")

        thickness = plan.get("wallThickness", 0.12)
        if thickness is not None and thickness < MIN_WALL_THICKNESS:
            errors.append(f"{at}.wallThickness = {thickness:g} must be at least {MIN_WALL_THICKNESS} m.")

        for d, doorway in enumerate(plan.get("doorways") or []):
            if not isinstance(doorway, dict):
                continue
            door_at = f"{at} doorways[{d}]"
            for side in ("roomA", "roomB"):
                index = doorway.get(side, -1)
                if index < -1 or index >= len(rooms):
                    errors.append(f"{door_at}.{side} = {index}: there is no room with that index "
                                  f"(0-{len(rooms) - 1}, or -1 for none).")
            width = doorway.get("width", 0.9)
            if width is not None and width < MIN_DOORWAY_WIDTH:
                errors.append(f"{door_at}.width = {width:g} must be at least {MIN_DOORWAY_WIDTH} m.")
            _far(errors, f"{door_at}.center", doorway.get("center"))

        for s, stroke in enumerate(plan.get("wallStrokes") or []):
            if isinstance(stroke, dict) and not _far(errors, f"{at} wallStrokes[{s}].a", stroke.get("a")):
                _far(errors, f"{at} wallStrokes[{s}].b", stroke.get("b"))

        for o, obstacle in enumerate(plan.get("obstacles") or []):
            if not isinstance(obstacle, dict):
                continue
            obstacle_at = f'{at} obstacles[{o}] "{obstacle.get("name", "Box")}"'
            size = obstacle.get("size") or {"x": 0.6, "y": 0.6}
            sx, sy = float(size.get("x", 0.0)), float(size.get("y", 0.0))
            if sx < MIN_OBSTACLE_SIZE or sy < MIN_OBSTACLE_SIZE:
                errors.append(f"{obstacle_at}.size = {sx:g} x {sy:g}: both sides must be at least {MIN_OBSTACLE_SIZE} m.")
            _angle(errors, f"{obstacle_at}.rotation", obstacle.get("rotation"))
            _far(errors, f"{obstacle_at}.center", obstacle.get("center"))

        _far(errors, f"{at}.robotSpawn", plan.get("robotSpawn"))
    return errors


def warnings(job):
    """Warnings about a normalised, valid job's floor plans, as run with the cell sizes of their configurations."""
    found = []
    plans = job.get("floorPlans") or []
    configs = job.get("configurations") or []
    for i, plan in enumerate(plans):
        at = f'Floor plan "{plan.get("name") or "Untitled floor plan"}" (floorPlans[{i}])'
        valid = [room for room in plan.get("rooms") or [] if room and len(room.get("outline") or []) >= 3]
        for room in valid:
            outline = [_xy(p) for p in room["outline"]]
            area = _area(outline)
            if 1e-6 < area < math.pi * VACUUM_RADIUS ** 2:
                found.append(f'{at}: room "{room.get("name", "Room")}" is {area:.3g} m², smaller than the vacuum, so it can\'t be '
                             "cleaned and will register 0% coverage.")
            if len(outline) > WARN_CORNERS_PER_ROOM:
                found.append(f'{at}: room "{room.get("name", "Room")}" has {len(outline)} corners. Above about '
                             f"{WARN_CORNERS_PER_ROOM} each run sets up and runs slowly.")
        if len(valid) > WARN_ROOMS:
            found.append(f"{at} has {len(valid)} rooms. Above about {WARN_ROOMS} rooms, setting up each run can take many minutes, "
                         "and the time before a run starts isn't covered by maxRealSecondsPerRun.")

        sizes = [(configs[run["configuration"]].get("simulation") or {}).get("cellSizeMeters", DEFAULT_CELL_SIZE)
                 for run in job.get("runs") or [] if run.get("floorPlan") == i and 0 <= run.get("configuration", -1) < len(configs)]
        points = [_xy(p) for room in valid for p in room["outline"]]
        if sizes and points:
            finest = min(sizes)
            width = max(x for x, _ in points) - min(x for x, _ in points)
            height = max(y for _, y in points) - min(y for _, y in points)
            cells = math.ceil(width / finest) * math.ceil(height / finest)
            if cells > WARN_GRID_CELLS:
                found.append(f"{at} is {width:.1f} x {height:.1f} m: at {finest:g} m cells that is {cells / 1e6:.1f} million grid cells. "
                             f"Above about {WARN_GRID_CELLS // 1_000_000} million a run is likely to run out of memory or take a very "
                             "long time. Use bigger cells or a smaller plan.")
    return found
