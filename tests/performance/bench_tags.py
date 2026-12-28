"""A fixed 1000-block comparison. No transport imports."""

import argparse
import re
import sys
from bench_common import Trial, require

NAME = "M36_TAGGED"
N = 1000


def trial(channel):
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    choices = ["prepare", "read", "attributes", "move", "insert"] if channel == "net" else ["read"]
    parser.add_argument("--case", choices=choices, required=True)
    args = parser.parse_args()
    args.size, args.alias, args.scope = N, "A", "full"
    require(re.fullmatch("m3[A-Za-z0-9_-]{1,46}", args.run) and re.fullmatch("[a-fA-F0-9]{32}", args.session)
            and 0 < args.pid < 2**31 and sys.flags.isolated and sys.flags.dont_write_bytecode
            and sys.maxsize > 2**32, "Require -I -B and an explicit M3 Lab identity")
    return Trial(channel, args)


def specification(i, layer, mode):
    moving = mode == "move"
    x, y = 50 + 100*(i % 40) + 7*moving, 50 + 30*(i//40) + 11*moving
    attrs = {"ID": ("REV-" if mode == "attributes" else "ID-") + f"{i+1:04d}", "KEEP": f"KEEP-{i+1:04d}"}
    return dict(type="BlockReference", layer=layer, name=NAME, position=[x, y, 0], attributes=attrs)


def expected(layer, mode):
    rows = []
    for i in range(2*N if mode == "insert" else N):
        spec = specification(i, layer, mode)
        x, y, z = spec["position"]
        attrs = tuple((key, spec["attributes"][key], (x, y+dy, z)) for key, dy in (("ID", 2), ("KEEP", 8)))
        rows.append((NAME, layer, (x, y, z), attrs))
    return rows
