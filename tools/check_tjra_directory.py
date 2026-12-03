#!/usr/bin/env python3
"""Read-only deployment check for explicitly authorized TJRA endpoints.

Checks trusted HTTPS health/no relay route and one IPv4 STUN binding.
No credentials, no control sessions, no TURN allocations, no changes.
An affirmative result does NOT prove NAT traversal, authentication,
or that all relay protocols are disabled on the infrastructure.
"""
import argparse
import http.client
import json
import secrets
import socket
import ssl
import struct
from urllib.parse import urlsplit

COOKIE = 0x2112A442
MAX_HEALTH = 4096


def parse_directory(value):
    uri = urlsplit(value)
    if (uri.scheme != "https" or not uri.hostname or uri.username is not None
            or uri.password is not None or uri.path not in ("", "/")
            or uri.query or uri.fragment):
        raise ValueError("HTTPS origin required (no credentials or path)")
    port = uri.port if uri.port is not None else 443
    if not 1 <= port <= 65535:
        raise ValueError("Invalid Directory port")
    return uri.hostname, port


def parse_stun(value):
    if not value.startswith("stun:"):
        raise ValueError("STUN endpoint required, TURN is not supported")
    uri = urlsplit("udp://" + value[5:])
    if (not uri.hostname or uri.username is not None or uri.password is not None
            or uri.path or uri.query or uri.fragment or uri.port is None
            or not 1 <= uri.port <= 65535 or ":" in uri.hostname):
        raise ValueError("Use stun:IPv4-hostname:port")
    return uri.hostname, uri.port


def check_directory(host, port, timeout):
    def get(path):
        # No redirects, no proxy, no TLS trust bypass.
        conn = http.client.HTTPSConnection(host, port, timeout=timeout,
                                           context=ssl.create_default_context())
        try:
            conn.request("GET", path, headers={"Accept": "application/json",
                                               "Connection": "close"})
            with conn.getresponse() as response:
                body = response.read(MAX_HEALTH + 1)
                if len(body) > MAX_HEALTH:
                    raise ValueError("Oversized Directory response")
                return response.status, body
        finally:
            conn.close()

    status, body = get("/health")
    if status != 200:
        raise ValueError("Directory health HTTP status is not 200")
    payload = json.loads(body)
    if not isinstance(payload, dict) or payload.get("status") != "ready" or payload.get("relay") is not False:
        raise ValueError("Directory health must report ready and relay=false")
    if get("/v1/relay")[0] != 404:
        raise ValueError("Unexpected Directory relay route status")


def binding_request(transaction):
    if len(transaction) != 12:
        raise ValueError("Invalid STUN transaction length")
    return struct.pack("!HHI12s", 0x0001, 0, COOKIE, transaction)


def validate_binding(data, transaction):
    if len(data) < 20 or len(data) > 4096:
        raise ValueError("Invalid STUN response length")
    kind, length, cookie, received = struct.unpack("!HHI12s", data[:20])
    if kind != 0x0101 or cookie != COOKIE or received != transaction:
        raise ValueError("STUN response does not match Binding transaction")
    if length != len(data) - 20 or length % 4:
        raise ValueError("Invalid STUN attribute length")
    mapped = False
    pos = 20
    while pos < len(data):
        if pos + 4 > len(data):
            raise ValueError("Truncated STUN attribute")
        attr, size = struct.unpack("!HH", data[pos:pos + 4])
        pos += 4
        end = pos + size
        padded = pos + ((size + 3) & ~3)
        if end > len(data) or padded > len(data):
            raise ValueError("Truncated STUN attribute value")
        if attr == 0x0020:
            if mapped or size != 8 or data[pos:pos + 2] != b"\x00\x01":
                raise ValueError("Invalid IPv4 XOR-MAPPED-ADDRESS")
            port = struct.unpack("!H", data[pos + 2:pos + 4])[0] ^ (COOKIE >> 16)
            address = struct.unpack("!I", data[pos + 4:end])[0] ^ COOKIE
            if port == 0 or address == 0 or address == 0xFFFFFFFF:
                raise ValueError("Invalid mapped endpoint")
            mapped = True
        pos = padded
    if not mapped:
        raise ValueError("STUN Binding response lacks IPv4 XOR-MAPPED-ADDRESS")


def check_stun(host, port, timeout):
    # One explicitly configured IPv4 destination, connected UDP filters sources.
    endpoints = socket.getaddrinfo(host, port, socket.AF_INET, socket.SOCK_DGRAM)
    if not endpoints:
        raise ValueError("STUN host has no IPv4 address")
    transaction = secrets.token_bytes(12)
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as udp:
        udp.settimeout(timeout)
        udp.connect(endpoints[0][4])
        udp.send(binding_request(transaction))
        validate_binding(udp.recv(4097), transaction)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--directory", required=True)
    parser.add_argument("--stun", required=True)
    parser.add_argument("--timeout", type=float, default=5.0)
    parser.add_argument("--authorized-endpoints", action="store_true",
                        help="Confirm you own or are authorized to test both endpoints")
    args = parser.parse_args()
    if not args.authorized_endpoints:
        parser.error("Explicit authorization is required")
    if not 0.1 <= args.timeout <= 15:
        parser.error("Timeout must be 0.1 to 15 seconds")
    try:
        directory = parse_directory(args.directory)
        stun = parse_stun(args.stun)
    except ValueError as exc:
        parser.error(str(exc))
    failed = False
    for name, action, endpoint in (
        ("HTTPS_DIRECTORY", check_directory, directory),
        ("STUN_BINDING", check_stun, stun),
    ):
        try:
            action(*endpoint, args.timeout)
            print(name + "=PASS")
        except (OSError, ValueError, http.client.HTTPException) as exc:
            print(name + "=FAIL (" + type(exc).__name__ + ")")
            failed = True
    print("P2P_NAT_AND_REMOTE_DESKTOP=NOT_TESTED")
    print("TURN_DISABLED=REQUIRES_CONFIGURATION_VERIFICATION")
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
