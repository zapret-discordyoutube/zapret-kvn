"""Reads the QR pictures the app wrote (tests: KVN_QR_PROOF_DIR) with a real decoder and compares the text with what was encoded.

Usage: python qr_decode_check.py <folder with qrN.png + qrN.txt>   (needs: pip install zxing-cpp pillow)
Exit 0 when every picture decodes to exactly its text; prints one line per picture.
"""
import pathlib
import sys

import zxingcpp
from PIL import Image


def main(folder: str) -> int:
    pictures = sorted(pathlib.Path(folder).glob("qr*.png"))
    if not pictures:
        print("no pictures in", folder)
        return 2
    bad = 0
    for png in pictures:
        expected = png.with_suffix(".txt").read_text(encoding="utf-8")
        found = [r for r in zxingcpp.read_barcodes(Image.open(png)) if r.format == zxingcpp.BarcodeFormat.QRCode]
        text = found[0].text if found else None
        ok = text == expected
        bad += 0 if ok else 1
        print(f"{png.name}: {'OK' if ok else 'MISMATCH'} {'' if ok else repr(text)}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
