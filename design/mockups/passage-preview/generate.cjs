// Create only local synthetic test audio. No network, external recordings or persistent store.
const {execFileSync} = require("node:child_process");
const {mkdirSync, writeFileSync} = require("node:fs");
const {resolve} = require("node:path");
const {anchors} = require("./passage.js");

const output = resolve(__dirname, "../../../.tmp/passage");
mkdirSync(output, {recursive: true});
const rate = 16000;
const bytesPerMs = 2 * rate / 1000;
const clips = {};
for (const section of new Set(anchors.map(a => a.section))) {
    const cues = anchors.filter(a => a.section === section);
    const pcm = Buffer.alloc(Math.max(...cues.map(a => a.end)) * bytesPerMs);
    for (const {words, start, end} of cues) {
        if (!/^[A-Za-z ]+$/.test(words)) throw Error("Use plain English words in this fixture");
        const speech = execFileSync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i",
            "flite=voice=slt:text=" + words, "-ar", String(rate), "-ac", "1", "-f", "s16le", "-"]);
        if (!speech.length || speech.length > (end - start) * bytesPerMs) throw Error("Check cue spacing");
        speech.copy(pcm, start * bytesPerMs);
        console.log("Sample section", section, "starts at", start, "ms, speech length", speech.length / bytesPerMs, "ms");
    }
    const wav = execFileSync("ffmpeg", ["-v", "error", "-f", "s16le", "-ar", String(rate), "-ac", "1",
        "-i", "-", "-f", "wav", "-"], {input: pcm});
    clips[section] = "data:audio/wav;base64," + wav.toString("base64");
}
writeFileSync(resolve(output, "samples.js"), "const samples = " + JSON.stringify(clips) + ";\n");
