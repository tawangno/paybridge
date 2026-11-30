#!/usr/bin/env python3
"""Generate signature test vectors for MockPay A and MockPay B.

Written from the spec only (standard library; never calls the C# code), so the
C# signers are checked against an independent implementation.

    python tools/test-vectors/generate.py           # rewrite vectors.json
    python tools/test-vectors/generate.py --check   # fail if vectors.json is stale

Requires Python 3.11+.
"""

from __future__ import annotations

import base64
import hashlib
import hmac
import json
import math
import sys
from pathlib import Path

OUTPUT = Path(__file__).with_name("vectors.json")

# Fake secrets: test-only values, never used anywhere else.
SECRET_A = "vector-secret-mockpay-a-0123456789"
SECRET_B = "vector-secret-mockpay-b-0123456789"


# --- MockPay A -------------------------------------------------------------------------------
# Every field except "sign" whose value is non-empty, keys sorted ordinally (UTF-16 code units),
# joined as k=v with "&", then "&key=<secret>", SHA-256, upper-case hex.

def utf16_key(text: str) -> bytes:
    return text.encode("utf-16-be")


def mockpay_a_signing_string(fields: dict[str, str], secret: str) -> str:
    items = sorted(((k, v) for k, v in fields.items() if k != "sign" and v != ""), key=lambda kv: utf16_key(kv[0]))
    return "".join(f"{k}={v}&" for k, v in items) + "key=" + secret


def mockpay_a_sign(fields: dict[str, str], secret: str) -> str:
    return hashlib.sha256(mockpay_a_signing_string(fields, secret).encode("utf-8")).hexdigest().upper()


# --- MockPay B -------------------------------------------------------------------------------
# JCS (RFC 8785) canonical JSON, HMAC-SHA256 with the secret, Base64.

def jcs_string(value: str) -> str:
    out = ['"']
    for ch in value:
        code = ord(ch)
        if ch == '"':
            out.append('\\"')
        elif ch == "\\":
            out.append("\\\\")
        elif ch == "\b":
            out.append("\\b")
        elif ch == "\f":
            out.append("\\f")
        elif ch == "\n":
            out.append("\\n")
        elif ch == "\r":
            out.append("\\r")
        elif ch == "\t":
            out.append("\\t")
        elif code < 0x20:
            out.append(f"\\u{code:04x}")
        else:
            out.append(ch)
    out.append('"')
    return "".join(out)


def jcs_number(value: float | int) -> str:
    """ECMAScript Number::toString via Python's shortest round-trip repr."""
    number = float(value)
    if not math.isfinite(number):
        raise ValueError("non-finite number")
    if number == 0:
        return "0"
    sign = "-" if number < 0 else ""
    mantissa, _, exp = repr(abs(number)).partition("e")
    exponent = int(exp) if exp else 0
    whole, _, frac = mantissa.partition(".")
    digits = whole + frac
    point = len(whole) + exponent
    stripped = digits.lstrip("0")
    point -= len(digits) - len(stripped)
    digits = stripped.rstrip("0")
    k, n = len(digits), point
    if k <= n <= 21:
        body = digits + "0" * (n - k)
    elif 0 < n <= 21:
        body = digits[:n] + "." + digits[n:]
    elif -6 < n <= 0:
        body = "0." + "0" * (-n) + digits
    else:
        e = n - 1
        lead = digits if k == 1 else digits[0] + "." + digits[1:]
        body = f"{lead}e{'+' if e >= 0 else '-'}{abs(e)}"
    return sign + body


def jcs(value) -> str:
    if value is None:
        return "null"
    if value is True:
        return "true"
    if value is False:
        return "false"
    if isinstance(value, str):
        return jcs_string(value)
    if isinstance(value, (int, float)):
        return jcs_number(value)
    if isinstance(value, list):
        return "[" + ",".join(jcs(v) for v in value) + "]"
    if isinstance(value, dict):
        keys = sorted(value, key=utf16_key)
        return "{" + ",".join(jcs_string(k) + ":" + jcs(value[k]) for k in keys) + "}"
    raise TypeError(type(value))


def mockpay_b_sign(canonical: str, secret: str) -> str:
    return base64.b64encode(hmac.new(secret.encode("utf-8"), canonical.encode("utf-8"), hashlib.sha256).digest()).decode("ascii")


# --- Fixed inputs ----------------------------------------------------------------------------

A_CASES = [
    ("create-payment", {
        "merchantId": "M001", "reference": "ORDER-1001", "amount": "15000", "currency": "THB",
        "callbackUrl": "https://merchant.example/callbacks/mockpay-a",
    }),
    ("create-with-simulate-and-empty-field", {
        "merchantId": "M001", "reference": "ORDER-1002", "amount": "1", "currency": "THB",
        "callbackUrl": "https://merchant.example/cb", "simulate": "timeout", "note": "",
    }),
    ("query", {"merchantId": "M001", "reference": "ORDER-1001"}),
    ("callback-success", {
        "merchantId": "M001", "reference": "ORDER-1001", "transactionId": "A0123456789ABCDEF01234567",
        "amount": "99999999", "currency": "THB", "status": "SUCCESS", "type": "payment",
    }),
    ("ordinal-case-and-unicode", {"alpha": "1", "Zeta": "2", "beta": "ไทย", "_under": "x", "sign": "IGNORED"}),
    ("reserved-characters-in-values", {"a": "x=1&y=2", "b": "space and +plus", "c": "100%"}),
]

B_CASES = [
    ("create-payment", {
        "merchantId": "M001", "reference": "ORDER-2001", "amount": "150.00", "currency": "THB",
        "callbackUrl": "https://merchant.example/callbacks/mockpay-b",
    }),
    ("create-with-simulate", {
        "simulate": "duplicate_callback", "reference": "ORDER-2002", "merchantId": "M001",
        "amount": "0.01", "currency": "THB", "callbackUrl": "https://merchant.example/cb",
    }),
    ("query", {"reference": "ORDER-2001", "merchantId": "M001"}),
    ("callback-success", {
        "type": "payment", "transactionId": "B0123456789ABCDEF01234567", "status": "SUCCESS",
        "reference": "ORDER-2001", "message": "OK", "merchantId": "M001", "currency": "THB",
        "code": "0000", "amount": "999999.99",
    }),
    ("escaping-and-unicode", {"note": "ไทย \"quoted\" back\\slash\n\t\u000f/ €", "emoji": "😀"}),
    ("utf16-key-order", {"דּ": "hebrew", "\U0001F600": "smiley", "€": "euro", "a": "a", "B": "B", "\r": "cr"}),
    ("numbers-and-literals", {"int": 42, "neg": -7, "zero": 0, "big": 1e21, "small": 1e-7, "frac": 4.5,
                              "t": True, "f": False, "n": None, "list": [3, "x", [], {}]}),
]


def build() -> dict:
    return {
        "description": "Signature vectors generated by tools/test-vectors/generate.py from the spec. Do not edit by hand.",
        "mockpay_a": {
            "secret": SECRET_A,
            "cases": [
                {
                    "name": name,
                    "fields": fields,
                    "signing_string": mockpay_a_signing_string(fields, SECRET_A),
                    "sign": mockpay_a_sign(fields, SECRET_A),
                }
                for name, fields in A_CASES
            ],
        },
        "mockpay_b": {
            "secret": SECRET_B,
            "cases": [
                {
                    # The input is serialised with indentation and in insertion order, so it is NOT canonical.
                    "name": name,
                    "input": json.dumps(body, ensure_ascii=False, indent=2),
                    "canonical": jcs(body),
                    "signature": mockpay_b_sign(jcs(body), SECRET_B),
                }
                for name, body in B_CASES
            ],
        },
    }


def render() -> str:
    return json.dumps(build(), ensure_ascii=False, indent=2) + "\n"


def main(argv: list[str]) -> int:
    content = render()
    if "--check" in argv:
        current = OUTPUT.read_text(encoding="utf-8") if OUTPUT.exists() else ""
        if current != content:
            print(f"{OUTPUT} is out of date; run tools/test-vectors/generate.py", file=sys.stderr)
            return 1
        print(f"{OUTPUT} is up to date")
        return 0
    OUTPUT.write_text(content, encoding="utf-8", newline="\n")
    print(f"wrote {OUTPUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
