"""Exercise the mock through a private loopback server. No Engine or Dashboard."""
from argparse import ArgumentParser
from base64 import b64encode
from hashlib import sha256
from io import BytesIO
import json
import subprocess
import wave
from http.server import BaseHTTPRequestHandler, HTTPServer
from mimetypes import guess_type
from pathlib import Path
from shutil import which
from threading import Thread

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
QA = ROOT / ".tmp/passage"
WEB = ROOT / "src/MediaEngine.Web/wwwroot"
ASSETS = [
    HERE / name for name in ("index.html", "preview.css", "passage.js", "preview.js")
] + [
    WEB / "tuvima.tokens.css", WEB / "fonts/InterVariable.woff2", WEB / "fonts/TuvimaSans-Variable.woff2",
    QA / "samples.js",
]
FILES = {"/" + path.relative_to(ROOT).as_posix(): path for path in ASSETS}


def recording_review(directory, starts):
    """Decode just two manually identified passages. Never infer timing from a synthetic clip."""
    samples, offsets = {}, {}
    digest = sha256()
    previous = None
    for section, start in zip((6, 13), starts, strict=True):
        path = directory / f"frankenstein_{section:02}_shelley.mp3"
        if not path.is_file() or not 0 <= start <= 90000:
            raise ValueError(f"Section {section} needs a regular MP3 and a start in the first 90 seconds")
        with path.open("rb") as stream:
            prefix = stream.read(1024 * 1024)
        pcm = subprocess.run([
            "ffmpeg", "-v", "error", "-protocol_whitelist", "pipe", "-f", "mp3", "-i", "pipe:0",
            "-ss", f"{start / 1000:.3f}", "-t", "5", "-ar", "16000", "-ac", "1", "-f", "s16le", "pipe:1",
        ], input=prefix, capture_output=True, timeout=10, check=True).stdout
        if len(pcm) != 160000 or not any(pcm):
            raise ValueError(f"No complete excerpt for section {section}")
        if pcm == previous:
            raise ValueError("Repeated excerpt across different chapters")
        previous = pcm
        digest.update(start.to_bytes(4, "big"))
        digest.update(pcm)
        clip = BytesIO()
        with wave.open(clip, "wb") as wav:
            wav.setparams((1, 2, 16000, 0, "NONE", ""))
            wav.writeframes(pcm)
        samples[section] = "data:audio/wav;base64," + b64encode(clip.getvalue()).decode()
        offsets[section] = start
    review = {"id": digest.hexdigest(), "offsets": offsets}
    return f"const samples = {json.dumps(samples)}; const recording = {json.dumps(review)};".encode()


class Handler(BaseHTTPRequestHandler):
    review = None

    def do_GET(self):
        path = FILES.get(self.path)
        if self.headers.get("Host") != f"127.0.0.1:{self.server.server_port}":
            self.send_error(403)
            return
        if not path or (not path.is_file() and not (self.review and path == QA / "samples.js")):
            self.send_error(404)
            return
        data = self.review if self.review and path == QA / "samples.js" else path.read_bytes()
        self.send_response(200)
        self.send_header("Cache-Control", "no-store")
        self.send_header("Cross-Origin-Resource-Policy", "same-origin")
        self.send_header("Content-Type", guess_type(path)[0] or "application/octet-stream")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


def check(browser, url, width, height):
    page = browser.new_page(viewport={"width": width, "height": height})
    page.set_default_timeout(10000)
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.on("request", lambda r: errors.append(r.url) if not r.url.startswith(url + "/") else None)
    page.goto(url + "/design/mockups/passage-preview/index.html")
    page.evaluate("document.fonts.ready")
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    assert page.locator("main").evaluate("m => m.scrollWidth <= m.clientWidth")
    assert page.evaluate("document.fonts.check('16px Inter')")
    page.locator("audio").evaluate("""a => {
        window.starts = [];
        a.addEventListener('playing', () => window.starts.push([a.src === samples[6] ? 6 : 13, a.currentTime]));
    }""")
    saved = page.locator(".places").inner_text()
    page.screenshot(path=QA / f"places-{width}.png")
    for button in page.locator("main button").all():
        button.evaluate("b => b.scrollIntoView({block:'center'})")
        assert button.evaluate("""b => {
            const r = b.getBoundingClientRect();
            return r.height >= 44 && r.bottom <= document.querySelector('footer').getBoundingClientRect().top;
        }""")
    page.get_by_role("button", name="Continue in audiobook").click()
    if Handler.review:
        assert "Possible match" in page.inner_text("#confidence")
        assert "Unverified" in page.inner_text(".note")
        assert "Section 6" in page.inner_text("#destination")
    else:
        assert "High confidence" in page.inner_text("#confidence")
        assert "Section 6 · 0:05" == page.inner_text("#destination")
    assert page.locator("audio").evaluate("a => !a.src")
    page.screenshot(path=QA / f"audio-{width}.png")
    page.keyboard.press("Escape")
    assert page.locator("audio").evaluate("a => !a.src")
    assert page.locator("#listenHere").evaluate("b => b === document.activeElement")
    page.keyboard.press("Enter")
    page.get_by_role("button", name="Play this passage").click()
    page.wait_for_function("window.starts.some(([section]) => section === 6)")
    start = page.evaluate("window.starts.find(([section]) => section === 6)[1]")
    assert abs(start - (0 if Handler.review else 5)) < .1, start
    page.get_by_role("button", name="Pause sample").click()
    page.get_by_role("button", name="Continue in ebook").click()
    assert "Possible match" in page.inner_text("#confidence")
    assert "Vol. 2 · Chapter 1 · Paragraph 1" == page.inner_text("#destination")
    page.screenshot(path=QA / f"ebook-{width}.png")
    page.click("#cancel")
    assert page.locator("audio").evaluate("a => a.paused")
    page.click("#readHere")
    page.get_by_role("button", name="Read this passage").click()
    assert "Nothing is more" in page.inner_text("#result")
    assert page.locator(".places").inner_text() == saved
    page.click("#listen")
    page.wait_for_function("window.starts.some(([section]) => section === 13)")
    start = page.evaluate("window.starts.find(([section]) => section === 13)[1]")
    assert abs(start - (0 if Handler.review else 1.8)) < .1, start
    page.click("#read")
    assert page.locator("audio").evaluate("a => a.paused")
    assert "He passed" in page.inner_text("#result")
    page.select_option("#edition", "1831")
    assert "No match" in page.inner_text("#notice")
    assert page.get_by_role("button", name="Continue in", exact=False).count() == 0
    page.click("#read")
    assert "Genevese" in page.inner_text("#result")
    page.screenshot(path=QA / f"separate-{width}.png")
    page.select_option("#edition", "1818")
    assert page.locator(".places").inner_text() == saved
    assert page.locator("audio").count() == 1
    assert page.evaluate("localStorage.length === 0 && sessionStorage.length === 0")
    if width == 390:
        page.route("**/samples.js", lambda route: route.abort())
        page.reload()
        assert page.get_by_role("button", name="Continue in", exact=False).count() == 0
        page.click("#listen")
        assert "Sample unavailable" in page.inner_text("#result")
        page.click("#read")
        assert "He passed" in page.inner_text("#result")
    assert not errors, errors
    page.close()
    print(f"Passed {width} × {height}", flush=True)


if __name__ == "__main__":
    parser = ArgumentParser()
    parser.add_argument("--serve", action="store_true", help="Show the demo on loopback without starting tests")
    parser.add_argument("--recordings", type=Path, help="Local LibriVox 2030 MP3 folder for manual review")
    parser.add_argument("--start-ms", type=int, nargs=2, metavar=("SECTION_06", "SECTION_13"))
    args = parser.parse_args()
    if args.recordings or args.start_ms:
        if not (args.recordings and args.start_ms):
            parser.error("Provide both the recordings folder and two manually checked starts")
        Handler.review = recording_review(args.recordings, args.start_ms)
    with HTTPServer(("127.0.0.1", 0), Handler) as server:
        url = f"http://127.0.0.1:{server.server_port}"
        if args.serve:
            print(url + "/design/mockups/passage-preview/index.html", flush=True)
            try:
                server.serve_forever()
            except KeyboardInterrupt:
                pass
            raise SystemExit()

        from playwright.sync_api import sync_playwright
        Thread(target=server.serve_forever, daemon=True).start()
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(executable_path=which("chromium"))
            for size in [(390, 844), (1280, 800), (320, 568), (768, 1024), (1920, 1080)]:
                check(browser, url, *size)
            browser.close()
        server.shutdown()
