// Run with two authorized local songs on the storage being measured.
// node tools/Measure-MusicDiscovery.mjs <playback-file> <analysis-file>
// Both decoded streams end in FFmpeg's null sink. Nothing is played or saved.
// This pressure probe measures processing gaps. It cannot certify a real player or a NAS.
import { spawn } from "node:child_process";
import { statSync } from "node:fs";
import { resolve, extname } from "node:path";
import { performance } from "node:perf_hooks";

const paths = process.argv.slice(2).map((value) => resolve(value));
const allowed = new Set([".mp3", ".flac", ".ogg", ".opus", ".wav", ".m4a"]);
if (paths.length !== 2 || paths.some((path) => !allowed.has(extname(path).toLowerCase()) || !statSync(path).isFile())) {
    throw new Error("Supply two local audio files. Use recordings of at least 30 seconds for a complete run.");
}

function decode(path, analyse) {
    const args = ["-nostdin", "-v", "error", "-threads", "1", "-filter_threads", "1", "-protocol_whitelist", "file"];
    if (!analyse) args.push("-progress", "pipe:1", "-stats_period", "0.25");
    args.push("-readrate", analyse ? "4" : "1", "-t", "30", "-i", path, "-map", "0:a:0", "-vn");
    if (analyse) args.push("-af", "aformat=sample_rates=16000:channel_layouts=mono,aspectralstats=win_size=1024:overlap=0,ametadata=print:file=-");
    args.push("-f", "null", "-");
    const started = performance.now();
    const child = spawn("ffmpeg", args, { timeout: analyse ? 15000 : 50000, stdio: ["ignore", "pipe", "ignore"] });
    let pending = "";
    let elapsed = 0;
    let measured = 0;
    let previous = started;
    let gaps = 0;
    let worst = 0;
    child.stdout.setEncoding("utf8");
    child.stdout.on("data", (chunk) => {
        const lines = (pending + chunk).split("\n");
        pending = lines.pop();
        for (const line of lines) {
            if (analyse) {
                if (line.startsWith("lavfi.aspectralstats.1.centroid=")) measured++;
                continue;
            }
            const match = /^out_time_us=(\d+)/.exec(line);
            if (match && Number(match[1]) > elapsed) {
                const now = performance.now();
                if (elapsed > 0) {
                    const gap = now - previous;
                    if (gap > 1000) gaps++;
                    worst = Math.max(worst, gap);
                }
                previous = now;
                elapsed = Number(match[1]);
            }
        }
    });
    return new Promise((yes, no) => {
        child.on("error", no);
        child.on("close", (code) => {
            if (code !== 0) {
                no(new Error("FFmpeg failed to finish within the budget. Check file access and local FFmpeg support."));
                return;
            }
            const wallMs = Math.round(performance.now() - started);
            yes(analyse ? { wallMs, measured } : { wallMs, audioSeconds: elapsed / 1e6, gaps, worstGapMs: Math.round(worst) });
        });
    });
}

const baseline = await decode(paths[0], false);
const [pressure, analysis] = await Promise.all([decode(paths[0], false), decode(paths[1], true)]);
const complete = baseline.audioSeconds >= 29 && pressure.audioSeconds >= 29 && analysis.measured >= 450;
console.log(JSON.stringify({ baseline, pressure, analysis, complete,
    additionalGaps: complete ? pressure.gaps - baseline.gaps : null }, null, 2));
