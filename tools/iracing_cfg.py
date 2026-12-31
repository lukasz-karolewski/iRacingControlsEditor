#!/usr/bin/env python3
"""View / edit iRacing controls.cfg (settings v20, controls v7 and v8).

  iracing_cfg.py show   controls.cfg [filter]     list bindings
  iracing_cfg.py export controls.cfg out.json     binary -> editable JSON
  iracing_cfg.py apply  in.json controls.cfg      write JSON edits into controls.cfg
                        [--dry-run]               (backs up controls.cfg first)

Close iRacing before applying. Records are fixed size, so edits are patched in
place and any bytes this tool does not understand are left alone.

Layout (little endian)
  00 'GFCC', u32 version, u32 size (= file length - 12), settings (see SETTINGS)
  9f 'LRTC', u32 version, u32 size, then control records:
     name\\0, u32 flag (meaning unknown), u32 allowed-type mask, u32 type,
     payload (v8: 56 bytes, v7: 40)
  axis:     u64 axis, instance GUID, [v8: product GUID], u32 direction, 12 pad
  button:   u64 buttons, u64 buttons 64-127 (top 4 bits = hat), 8 pad,
            instance GUID, [v8: product GUID]
  keyboard: u32 key, u32 modifiers, zeros
"""
import datetime, json, os, shutil, struct, sys, uuid

SETTINGS = [  # name, offset, struct format ('?' = one-byte bool)
    ("ClutchAssist", 0x0C, "I"), ("Gearbox", 0x10, "I"),
    ("WheelRange", 0x14, "I"), ("MapRange", 0x18, "I"),
    ("BrakeForceFactor", 0x28, "f"), ("ForceFeedbackEnable", 0x2E, "?"),
    ("ForceFeedbackStrength", 0x2F, "f"), ("ForceFeedbackDamping", 0x33, "f"),
    ("DrivingLine", 0x37, "?"), ("ThrottleAssistance", 0x38, "?"),
    ("BrakeAssistance", 0x39, "?"), ("AutoPitSpeedLimiter", 0x7A, "?"),
    ("ForceFeedbackUseLinearMode", 0x7B, "?"), ("ForceFeedbackMinForce", 0x7C, "f"),
    ("MouseDrivingSensitivity", 0x80, "f"),
    ("ForceFeedbackReduceForceWhenParked", 0x84, "?"),
    ("AutoWipers", 0x85, "?"), ("AutoTearOff", 0x86, "?"), ("PitExitLine", 0x87, "?"),
    ("AutoEngineStart", 0x88, "?"), ("ForceFeedbackWheelForce", 0x89, "f"),
    ("ForceFeedbackSmoothing", 0x8D, "f"), ("BrakeLoadCell", 0x91, "?"),
    ("ForceFeedbackAuto", 0x92, "?"), ("ForceFeedbackIntensity", 0x93, "f"),
    ("BrakeMaxRange", 0x97, "f"), ("ClutchBitepoint", 0x9B, "f"),
]
CTRL = 0x9F
TYPES = {"none": 0, "axis": 1, "button": 2, "keyboard": 4}
KEYS = {0x09: "Tab", 0x13: "Pause", 0x20: "Space", 0x21: "PageUp", 0x22: "PageDown",
        0x26: "Up", 0x28: "Down", 0x2C: "PrintScreen", 0x2D: "Insert", 0x2E: "Delete",
        0x6B: "Comma", 0x6D: "Period", 0x76: "RightBracket", 0x78: "LeftBracket"}
KEYS.update({c: chr(c) for c in [*range(0x30, 0x3A), *range(0x41, 0x5B)]})
KEYS.update({0xC4 + n: f"F{n}" for n in range(1, 13)})
KEYCODE = {v.lower(): k for k, v in KEYS.items()}
MODS = {"Shift": 0x030000, "Ctrl": 0x0C0000, "Alt": 0x300000}
HATS = {92: "hat-up", 93: "hat-right", 94: "hat-down", 95: "hat-left"}
HATBIT = {v: k for k, v in HATS.items()}


class CfgError(Exception):
    pass


def need(ok, msg):
    if not ok:
        raise CfgError(msg)


def parse(b):
    """-> (controls version, {name: (type offset, mask)})"""
    need(len(b) > CTRL + 12 and b[:4] == b"GFCC" and b[CTRL:CTRL + 4] == b"LRTC",
         "not a recognised controls.cfg")
    ver, size = struct.unpack_from("<II", b, 4)
    cver, csize = struct.unpack_from("<II", b, CTRL + 4)
    need(ver == 20 and cver in (7, 8), f"unsupported version {ver}/{cver}")
    o, end = CTRL + 12, CTRL + 12 + csize
    need(size == len(b) - 12 and end <= len(b), "size fields do not match the file")
    recs = {}
    while o < end:
        z = b.index(b"\0", o)
        name = b[o:z].decode("ascii")
        need(name and name not in recs, f"bad or duplicate control name at {o:#x}")
        recs[name] = (z + 9, struct.unpack_from("<I", b, z + 5)[0])
        o = z + 13 + plen(cver)
    need(o == end, "control records do not line up")
    return cver, recs


def plen(cver):
    return 56 if cver == 8 else 40


def guid(raw):
    return "{%s}" % str(uuid.UUID(bytes_le=bytes(raw))).upper()


def decode(raw, cver, alias):
    """type + payload bytes -> dict. alias(device bytes) -> device label"""
    t, d = struct.unpack_from("<I", raw)[0], raw[4:]
    g = 32 if cver == 8 else 16
    if t == 0 and not any(d):
        return {"type": "none"}
    if t == 1:
        r = {"type": "axis", "device": alias(d[8:8 + g]),
             "axis": struct.unpack_from("<Q", d)[0],
             "direction": struct.unpack_from("<I", d, 8 + g)[0]}
    elif t == 2:
        m = int.from_bytes(d[:16], "little")
        r = {"type": "button", "device": alias(d[24:24 + g]),
             "buttons": [HATS.get(i, i) for i in range(128) if m >> i & 1]}
    elif t == 4:
        key, mods = struct.unpack_from("<II", d)
        names = [n for n, v in MODS.items() if mods & v == v]
        r = {"type": "keyboard", "key": "+".join(names + [KEYS.get(key, f"0x{key:02X}")])}
    else:
        r = None
    # Anything not reproduced exactly is shown as raw hex rather than guessed at.
    devs = {}
    if r and "device" in r:
        devs[r["device"]] = bytes(d[8:8 + g] if t == 1 else d[24:24 + g])
    if r is None or encode(r, cver, devs) != bytes(raw):
        return {"type": "raw", "hex": bytes(raw).hex()}
    return r


def encode(r, cver, devs):
    n, t = plen(cver), r.get("type")
    allowed = {"none": set(), "axis": {"device", "axis", "direction"},
               "button": {"device", "buttons"}, "keyboard": {"key"}, "raw": {"hex"}}
    need(t in allowed, f"unknown type {t!r}")
    need(set(r) - {"type"} == allowed[t],
         f"type {t!r} needs exactly these fields: {sorted(allowed[t])}")
    if t == "raw":
        raw = bytes.fromhex(r["hex"])
        need(len(raw) == n + 4, "raw data has the wrong length")
        return raw
    if "device" in r:
        need(r["device"] in devs, f"unknown device {r['device']!r}")
        dev = devs[r["device"]]
    if t == "none":
        d = b""
    elif t == "axis":
        need(r["direction"] in (0, 1), "direction must be 0 or 1")
        d = struct.pack("<Q", r["axis"]) + dev + struct.pack("<I", r["direction"])
    elif t == "button":
        need(isinstance(r["buttons"], list) and r["buttons"], "buttons must be a non-empty list")
        m = 0
        for x in r["buttons"]:
            i = HATBIT.get(x, x)
            need(type(i) is int and 0 <= i < 128, f"bad button {x!r}")
            m |= 1 << i
        d = m.to_bytes(16, "little") + bytes(8) + dev
    else:
        *mods, key = r["key"].split("+")
        mv = 0
        for m in mods:
            need(m.strip().title() in MODS, f"unknown modifier {m!r}")
            mv |= MODS[m.strip().title()]
        key = key.strip().lower()
        code = KEYCODE.get(key)
        if code is None:
            need(key.startswith("0x"), f"unknown key {key!r}")
            code = int(key, 16)
        d = struct.pack("<II", code, mv)
    return struct.pack("<I", TYPES[t]) + d.ljust(n, b"\0")


def device_names(path):
    """GUID -> name from the joyCalib.yaml near controls.cfg, if there is one."""
    here, out = os.path.dirname(os.path.abspath(path)), {}
    for d in (here, os.path.join(here, "..", "..")):
        f = os.path.join(d, "joyCalib.yaml")
        if os.path.exists(f):
            name = ""
            for line in open(f, encoding="utf-8", errors="replace"):
                k, _, v = line.strip(" -\r\n").partition(":")
                v = v.strip().strip("'")
                if k == "DeviceName":
                    name = v
                elif k == "InstanceGUID":
                    out[v.upper()] = name
            break
    return out


def to_doc(b, path):
    cver, recs = parse(b)
    names, devs = device_names(path), {}

    def alias(raw):
        return devs.setdefault(bytes(raw), f"dev{len(devs) + 1}")
    controls = {n: decode(b[o:o + 4 + plen(cver)], cver, alias) for n, (o, _) in recs.items()}
    settings = {}
    for n, o, f in SETTINGS:
        v = struct.unpack_from("<" + f.replace("?", "B"), b, o)[0]
        settings[n] = float(f"{v:.9g}") if f == "f" else bool(v) if f == "?" and v < 2 else v
    devices = {}
    for raw, a in devs.items():
        devices[a] = {"name": names.get(guid(raw[:16]), "?"), "instance": guid(raw[:16])}
        if cver == 8:
            devices[a]["product"] = guid(raw[16:])
    return {"controls_version": cver, "settings": settings, "devices": devices,
            "controls": controls}


def from_doc(doc, base):
    cver, recs = parse(base)
    need(doc["controls_version"] == cver, "JSON was exported from a different file version")
    out, devs = bytearray(base), {}
    for a, d in doc["devices"].items():
        devs[a] = uuid.UUID(d["instance"]).bytes_le
        if cver == 8:
            devs[a] += uuid.UUID(d["product"]).bytes_le
    known = {n: (o, f) for n, o, f in SETTINGS}
    for n, v in doc["settings"].items():
        need(n in known, f"unknown setting {n}")
        o, f = known[n]
        if f == "?":
            need(type(v) in (bool, int), f"{n} must be true or false")
        struct.pack_into("<" + f.replace("?", "B"), out, o, v)
    for n, r in doc["controls"].items():
        need(n in recs, f"unknown control {n}")
        o, mask = recs[n]
        try:
            raw = encode(r, cver, devs)
        except (CfgError, ValueError, TypeError, AttributeError, struct.error) as e:
            raise CfgError(f"{n}: {e}")
        if raw != base[o:o + len(raw)]:
            t = struct.unpack_from("<I", raw)[0]
            need(t & ~mask == 0, f"{n} cannot be bound to type {r['type']!r}")
        out[o:o + len(raw)] = raw
    need(len(out) == len(base), "internal error: length changed")
    parse(bytes(out))
    return bytes(out)


def dumps(doc):
    """JSON with one line per setting, device and control."""
    parts = [f'  "controls_version": {doc["controls_version"]}']
    for k in ("settings", "devices", "controls"):
        rows = ",\n".join(f"    {json.dumps(n)}: {json.dumps(v)}" for n, v in doc[k].items())
        parts.append(f'  "{k}": {{\n{rows}\n  }}')
    return "{\n" + ",\n".join(parts) + "\n}\n"


def text(r):
    if r["type"] == "axis":
        return f"{r['device']} axis {r['axis']} direction {r['direction']}"
    if r["type"] == "button":
        return f"{r['device']} button " + ", ".join(map(str, r["buttons"]))
    return r.get("key") or r.get("hex") or "-"


def read(p):
    with open(p, "rb") as f:
        return f.read()


def main(a):
    if len(a) >= 2 and a[0] == "show":
        doc = to_doc(read(a[1]), a[1])
        for n, d in doc["devices"].items():
            print(n, d["instance"], d["name"])
        print()
        for n, r in doc["controls"].items():
            if len(a) > 2 and a[2].lower() not in n.lower() or len(a) < 3 and r["type"] == "none":
                continue
            print(f"{n:32}{text(r)}")
    elif len(a) == 3 and a[0] == "export":
        with open(a[2], "x", encoding="utf-8") as f:
            f.write(dumps(to_doc(read(a[1]), a[1])))
        print("wrote", a[2])
    elif len(a) in (3, 4) and a[0] == "apply" and a[3:] in ([], ["--dry-run"]):
        with open(a[1], encoding="utf-8") as f:
            doc = json.load(f)
        path, base = a[2], read(a[2])
        new = from_doc(doc, base)
        old_doc, new_doc = to_doc(base, path), to_doc(new, path)
        for n, v in new_doc["settings"].items():
            if v != old_doc["settings"][n]:
                print(f"{n}: {old_doc['settings'][n]} -> {v}")
        cver, recs = parse(base)
        for n, (o, _) in recs.items():
            if base[o:o + 4 + plen(cver)] != new[o:o + 4 + plen(cver)]:
                print(f"{n}: {text(old_doc['controls'][n])} -> {text(new_doc['controls'][n])}")
        if new == base:
            print("no changes")
        elif a[3:]:
            print("dry run, nothing written")
        else:
            bak = f"{path}.{datetime.datetime.now():%Y%m%d-%H%M%S-%f}.bak"
            shutil.copy2(path, bak)
            with open(path + ".tmp", "wb") as f:
                f.write(new)
            os.replace(path + ".tmp", path)
            print("saved; previous version is", bak)
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except (CfgError, OSError, KeyError, ValueError, struct.error) as e:
        sys.exit(f"error: {e!r}" if isinstance(e, KeyError) else f"error: {e}")
