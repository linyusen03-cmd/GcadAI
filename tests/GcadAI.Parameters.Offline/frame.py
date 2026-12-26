"""Generate offline V1.2 input only. All dimensions are mm in WCS; no CAD client."""
import json


def frame(span, first_height, second_height, origin):
    x, y, z = origin
    assert span > 0 and min(first_height, second_height) > 0
    a, b = [x, y, z], [x + span, y, z]
    a_top = [x, y + first_height, z]
    b_top = [x + span, y + second_height, z]
    params = {"span": span, "left_height": first_height, "right_height": second_height,
              "x": x, "y": y, "z": z, "offset": 500}
    geometry = {"p1": {"start": a, "end": a_top}, "p2": {"start": b, "end": b_top},
                "b1": {"start": a_top, "end": b_top},
                "d1": {"start": a, "end": b, "dim_line_point": [x + span / 2, y - params["offset"], z]}}
    return {k: {"value": v, "unit": "mm"} for k, v in params.items()}, geometry


def fixture(origin):
    parameters, geometry = frame(5000, 2000, 3000, origin)
    target, changes = frame(6000, 2000, 3000, origin)
    roles = {"p1": "左柱", "p2": "右柱", "b1": "斜梁", "d1": "柱距标注"}
    args = {"document_id": "offline-a", "space": "Model", "expected_insunits": 4,
            "group_id": "rack-01", "if_revision": 5}
    dim = {"type": "AlignedDimension", "layer": "尺寸", "dim_style": "测试标注"}
    line = {"type": "Line", "layer": "支架"}
    create = dict(args, parameters=parameters,
                  members=[{"id": name, "role": roles[name], "entity": {**(dim if name == "d1" else line), **shape}}
                           for name, shape in geometry.items()],
                  relations=[{"from": col, "to": item, "kind": kind} for col in ("p1", "p2")
                             for item, kind in (("b1", "supports"), ("d1", "dimensioned_by"))])
    update = dict(args, document_id="offline-reopened", if_revision=0, group_etag="from_read_group",
                  parameters=target, updates=[{"id": name, "set": shape} for name, shape in changes.items()])
    return {"create": create, "update": update}


if __name__ == "__main__":
    print(json.dumps([fixture([0, 0, 0]), fixture([34500000, 1200000, 12])], ensure_ascii=True))
