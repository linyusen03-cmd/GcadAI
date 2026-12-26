"""Explicit WCS coordinates for protocol v2. Geometry creation never depends on LASTPOINT."""

from math import cos, dist, isfinite, radians, sin


def _number(value):
    if type(value) not in (float, int) or not -1e12 <= value <= 1e12 or not isfinite(value):
        raise ValueError("要求范围内的有限数值。")
    return value


def _point(point):
    if not isinstance(point, (tuple, list)) or len(point) != 3:
        raise ValueError("点或位移必须提供三维坐标，平面任务也要明确标高。")
    return [_number(n) for n in point]


def relative(base, delta):
    """按同一坐标系和图纸单位叠加位移。"""
    return _point([a + b for a, b in zip(_point(base), _point(delta))])


def polar(base, distance, angle_deg, *, dz=0):
    """按图纸单位和相对于 X 正方向的逆时针角度计算终点。"""
    if _number(distance) < 0:
        raise ValueError("距离不得为负。")
    angle = radians(_number(angle_deg) % 360)
    return relative(base, [distance * cos(angle), distance * sin(angle), dz])


def to_wcs(point, active):
    """Transform an explicit point in the active UCS to WCS, without unit scaling."""
    if (active.get("insunits"), active.get("unit")) not in ((4, "mm"), (6, "m")):
        raise ValueError("图纸单位未定义、未支持或不一致。")
    data = active.get("ucs")
    if not isinstance(data, list) or len(data) != 16:
        raise ValueError("缺少 UCS 变换。")
    m = [_number(x) for x in data]
    axes = [m[i:i + 3] for i in (0, 4, 8)]
    x, y, z = axes
    cross = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]]
    if (m[12:] != [0, 0, 0, 1] or dist(cross, z) > 1e-9 or
            any(abs(dist(a, [0, 0, 0])-1) > 1e-9 for a in axes) or
            abs(sum(a * b for a, b in zip(x, y))) > 1e-9):
        raise ValueError("UCS 必须为正交、右手且无额外比例的变换。")
    xyz = _point(point)
    return _point([sum(a * b for a, b in zip(axis, xyz)) + m[4*i + 3] for i, axis in enumerate(axes)])


def rectangle(first, opposite, *, layer):
    """WCS XY rectangle represented by a native closed lightweight polyline."""
    x, y, z = _point(first)
    u, v, w = _point(opposite)
    if z != w or min(abs(x - u), abs(y - v)) <= 1e-7 or not isinstance(layer, str) or not layer.strip():
        raise ValueError("矩形需要同标高的对角点、正边长和有效图层。")
    return {"type": "Polyline", "layer": layer, "closed": True,
            "vertices": [[x, y, z], [u, y, z], [u, v, z], [x, v, z]]}
