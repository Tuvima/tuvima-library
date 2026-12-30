"""Probe a generated test library on loopback. Use only a disposable fixture bearer via stdin."""

import argparse
import http.client
import re
import sys
import xml.etree.ElementTree as ET

ATOM = "{http://www.w3.org/2005/Atom}"
ROOT = "/read/opds"
GUID = r"[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}"


def probe(port, token):
    if not token:
        raise ValueError("Expected a disposable fixture bearer on stdin.")

    def get(path, status, method="GET", **headers):
        # No redirects, origin changes, credentials in URLs, or downloaded files on disk.
        connection = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
        try:
            connection.request(method, path, headers={"Authorization": "Bearer " + token, **headers})
            response = connection.getresponse()
            if response.status != status:
                raise ValueError(f"Expected HTTP {status}, got {response.status}")
            return response.headers.get_content_type(), response.read(1024 * 1024)
        finally:
            connection.close()

    get(ROOT, 200, method="HEAD")
    page = ROOT
    seen = set()
    for number in range(1, 101):
        mime, body = get(page, 200)
        feed = ET.fromstring(body)
        if mime != "application/atom+xml" or feed.tag != ATOM + "feed":
            raise ValueError("Expected an Atom feed.")
        search = feed.find(ATOM + "link[@rel='search']")
        if search is None or search.attrib.get("href") != "opds?q={searchTerms}":
            raise ValueError("Missing catalog search template.")
        for entry in feed.findall(ATOM + "entry"):
            link = entry.find(ATOM + "link[@rel='http://opds-spec.org/acquisition']")
            href = link.attrib["href"] if link is not None else ""
            if not re.fullmatch(GUID + "/file", href) or href in seen:
                raise ValueError("Invalid or duplicate acquisition link.")
            if not seen:
                get("/read/" + href, 200, method="HEAD")
                kind, sample = get("/read/" + href, 206, Range="bytes=0-3")
                if kind != link.attrib["type"] or len(sample) != 4:
                    raise ValueError("Unexpected acquisition response.")
            seen.add(href)
        continuation = feed.find(ATOM + "link[@rel='next']")
        if continuation is None:
            if not seen:
                raise ValueError("Expected at least one generated book.")
            print(f"Read {len(seen)} entries on {number} page(s) and verified a range download.")
            return
        href = continuation.attrib["href"]
        if not re.fullmatch(r"opds\?after=" + GUID, href):
            raise ValueError("Unexpected continuation.")
        page = "/read/" + href
    raise ValueError("Fixture exceeds 100 pages.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("port", type=int)
    probe(parser.parse_args().port, sys.stdin.readline().strip())
