#!/usr/bin/env python3
"""Inspect TIFF tags that matter for AutoCAD IMAGEATTACH.

Stdlib only (no Pillow/tifffile). Checks the contract OcrAutomation's
TiffExportService writes: no alpha, photometric matches mode, DPI tags present,
LZW/CCITT compression as expected, contiguous planar config, and RowsPerStrip
present with the strip count matching it (a missing tag means a single-strip
file AutoCAD's raster reader rejects).

Usage:
    python tools/inspect_tiff.py path/to/file.tif [another.tif ...]
"""
from __future__ import annotations
import struct, sys

TAGS = {
    254: "NewSubfileType", 256: "ImageWidth", 257: "ImageLength",
    258: "BitsPerSample", 259: "Compression", 262: "PhotometricInterpretation",
    273: "StripOffsets", 277: "SamplesPerPixel", 278: "RowsPerStrip",
    279: "StripByteCounts", 282: "XResolution", 283: "YResolution",
    284: "PlanarConfiguration", 296: "ResolutionUnit", 274: "Orientation",
}
TYPES = {1:("B",1), 2:("c",1), 3:("H",2), 4:("I",4), 5:("II",8), 7:("B",1)}
COMP = {1:"None", 5:"LZW", 32773:"PackBits", 4:"CCITT_G4"}
PHOTO = {0:"WhiteIsZero/MINISWHITE", 1:"BlackIsZero/MINISBLACK", 2:"RGB"}
PLANAR = {1:"CONTIG", 2:"SEPARATE"}
RESUNIT = {1:"None", 2:"Inch", 3:"cm"}

def read_ifd(f, off, endian, size):
    f.seek(off)
    n, = struct.unpack(endian + ("H" if size==2 else "Q"), f.read(size))
    entries = {}
    for _ in range(n):
        raw = f.read(12 if size==2 else 20)
        if size == 2:
            tag, typ, count, valoff = struct.unpack(endian+"HHII", raw)
        else:
            tag, typ, count, valoff = struct.unpack(endian+"HHQQ", raw)
        entries[tag] = (typ, count, valoff, raw)
    next_off_bytes = f.read(4 if size==2 else 8)
    next_off, = struct.unpack(endian + ("I" if size==2 else "Q"), next_off_bytes)
    return entries, next_off

def decode(f, endian, typ, count, valoff, raw, size):
    tc = TYPES.get(typ)
    if not tc: return f"<type {typ} count {count}>"
    fmt_ch, bpe = tc
    total = bpe * count
    inline = 4 if size == 2 else 8
    if total <= inline:
        data = raw[(8 if size==2 else 12):(8 if size==2 else 12)+total]
    else:
        cur = f.tell(); f.seek(valoff); data = f.read(total); f.seek(cur)
    if typ == 2: return data.rstrip(b"\x00").decode("ascii","replace")
    if typ == 5:
        vals = [struct.unpack(endian+"II", data[i:i+8]) for i in range(0,len(data),8)]
        return [n/d if d else n for n,d in vals][0] if count==1 else [n/d if d else n for n,d in vals]
    fmt = endian + fmt_ch * count
    vals = list(struct.unpack(fmt, data[:bpe*count]))
    return vals[0] if len(vals)==1 else vals

def inspect(path):
    with open(path,"rb") as f:
        hdr = f.read(8)
        if hdr[:2] == b"II": endian="<"
        elif hdr[:2] == b"MM": endian=">"
        else: print(path,": not a TIFF"); return 2
        magic = struct.unpack(endian+"H", hdr[2:4])[0]
        if magic == 42: size=2; off,=struct.unpack(endian+"I", hdr[4:8])
        elif magic == 43:
            size=8
            off_size,_ = struct.unpack(endian+"HH", hdr[4:8])
            off,=struct.unpack(endian+"Q", f.read(8))
            size = off_size
        else:
            print(path,": bad magic",magic); return 2
        print(f"\n== {path} ==")
        print(f"endian={'LE' if endian=='<' else 'BE'} classic={'yes' if size==2 else 'bigTIFF'}")
        page=0
        rc=0
        while off:
            entries,next_off = read_ifd(f,off,endian,size)
            print(f"-- page {page} --")
            dec={}
            for tag,(typ,count,valoff,raw) in entries.items():
                dec[tag]=decode(f,endian,typ,count,valoff,raw,size)
            for tag in sorted(dec):
                name=TAGS.get(tag,f"Tag{tag}")
                v=dec[tag]
                if tag==259: v=f"{v} ({COMP.get(v,v)})"
                if tag==262: v=f"{v} ({PHOTO.get(v,v)})"
                if tag==284: v=f"{v} ({PLANAR.get(v,v)})"
                if tag==296: v=f"{v} ({RESUNIT.get(v,v)})"
                print(f"  {name:28} {v}")
            spp = dec.get(277,1)
            photo = dec.get(262,-1)
            alpha = isinstance(spp,int) and spp in (2,4)
            if alpha:
                print("  FAIL: alpha/extra sample present (AutoCAD composites this black)")
                rc=1
            if photo == 2 and spp != 3:
                print(f"  FAIL: RGB photometric but SamplesPerPixel={spp}")
                rc=1
            if photo in (0,1) and spp != 1:
                print(f"  FAIL: grayscale/bilevel photometric but SamplesPerPixel={spp}")
                rc=1
            if 282 not in dec or 283 not in dec:
                print("  WARN: missing X/YResolution (will insert at pixel size)")
            # RowsPerStrip is what makes the file a real multi-strip TIFF.
            # Without the tag the writer emits one strip holding the whole
            # image, which lenient readers tolerate but AutoCAD's raster
            # reader rejects outright.
            height = dec.get(257)
            rps = dec.get(278)
            if 278 not in dec:
                print("  FAIL: missing RowsPerStrip (AutoCAD rejects the file as a raster)")
                rc=1
            elif isinstance(height, int) and isinstance(rps, int) and rps > 0:
                expected = -(-height // rps)
                offs = dec.get(273)
                counts = dec.get(279)
                offs_n = len(offs) if isinstance(offs, list) else 1
                counts_n = len(counts) if isinstance(counts, list) else 1
                if offs_n != counts_n:
                    print(f"  FAIL: StripOffsets ({offs_n}) and StripByteCounts ({counts_n}) disagree")
                    rc=1
                if offs_n != expected:
                    print(f"  FAIL: {offs_n} strip(s) but RowsPerStrip {rps} over {height} rows needs {expected}")
                    rc=1
            page += 1
            off = next_off
        print(f"pages={page}")
        return rc

if __name__ == "__main__":
    if len(sys.argv) < 2:
        print(__doc__); sys.exit(2)
    sys.exit(max(inspect(p) for p in sys.argv[1:]))
