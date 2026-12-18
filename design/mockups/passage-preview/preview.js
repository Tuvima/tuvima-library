const byId = id => document.getElementById(id);
const {pair, saved, preview} = passage;
const dialog = document.querySelector("dialog");
const audio = byId("sample");
const progress = document.querySelector("progress");
const revised = {...pair, ebook: "pg:42324:1831:excerpt-v1"};
let context = pair;
let pending;
let playing = saved.audiobook;

function textPlace({volume, chapter, paragraph}) {
    return "Vol. " + volume + " · Chapter " + chapter + " · Paragraph " + paragraph;
}

function audioPlace({section, ms}) {
    if (passage.review) return "Section " + section + " · " + (passage.review.offsets[section] + ms) / 1000 + " s";
    const time = (ms / 1000).toFixed(ms % 1000 ? 1 : 0).padStart(ms % 1000 ? 4 : 2, "0");
    return "Section " + section + " · 0:" + time;
}

function showEdition() {
    context = byId("edition").value === "1818" ? pair : revised;
    byId("reading").textContent = context === pair ? textPlace(saved.ebook) : "Chapter 1 · Paragraph 1";
    byId("listening").textContent = audioPlace(saved.audiobook);
    byId("result").textContent = "";
    const clips = typeof samples !== "undefined" && samples[6] && samples[13];
    const available = clips && preview(context, "ebook", saved.ebook) && preview(context, "audiobook", saved.audiobook);
    byId("listenHere").hidden = byId("readHere").hidden = !available;
    byId("notice").textContent = !clips ? "No audio sample. You can still resume reading." : available ? "" :
        "No match. This recording follows the 1818 edition. Resume either saved place separately.";
}

function review(from) {
    const match = preview(context, from, saved[from]);
    if (!match) return;
    pending = {from, match};
    const toAudio = match.to === "audiobook";
    byId("heading").textContent = "Continue in " + match.to + "?";
    byId("confidence").textContent = match.confidence === "High"
        ? "High confidence · Exact sample cue" : "Possible match · Check the wording";
    byId("words").textContent = "“" + match.words + "…”";
    byId("destination").textContent = toAudio ? audioPlace(match.target) : textPlace(match.target);
    byId("confirm").textContent = toAudio ? "Play this passage" : "Read this passage";
    dialog.showModal();
}

function openText(label, words) {
    audio.oncanplaythrough = null;
    audio.pause();
    byId("result").textContent = label + " — “" + words + "…”";
    byId("result").scrollIntoView({block: "nearest"});
}

function playSample(place) {
    if (typeof samples === "undefined" || !samples[place.section]) return unavailable();
    const changed = playing.section !== place.section || !audio.src || audio.error;
    playing = place;
    byId("track").textContent = audioPlace(place);
    byId("result").textContent = "Sample · " + audioPlace(place);
    audio.pause();
    // A seek before the small WAV is buffered can silently start at zero.
    const seek = () => {
        audio.oncanplaythrough = null;
        audio.currentTime = place.ms / 1000;
        if (Math.abs(audio.currentTime - place.ms / 1000) > 0.01) return unavailable();
        play();
    };
    if (changed) {
        audio.preload = "auto";
        audio.src = samples[place.section];
    }
    if (audio.readyState === HTMLMediaElement.HAVE_ENOUGH_DATA) seek();
    else audio.oncanplaythrough = seek;
}

function unavailable() {
    audio.oncanplaythrough = null;
    byId("result").textContent = "Sample unavailable. Generate the local demo clips and try again.";
    byId("result").scrollIntoView({block: "nearest"});
}

function play() {
    audio.play().catch(error => {
        if (error.name !== "AbortError") unavailable();
    });
}

audio.onerror = unavailable;
byId("confirm").onclick = () => {
    const {from, match} = pending;
    const target = passage.confirm(context, from, match);
    dialog.close();
    if (!target) {
        byId("notice").textContent = "Match unavailable. Check your saved places.";
    } else if (match.to === "audiobook") {
        playSample(target);
    } else {
        openText(textPlace(target), match.words);
    }
};
byId("cancel").onclick = () => dialog.close();
dialog.onclose = () => { pending = null; };
byId("edition").onchange = showEdition;
byId("listenHere").onclick = () => review("ebook");
byId("readHere").onclick = () => review("audiobook");
byId("read").onclick = () => {
    // Independent 1831 opening, even though these few words are identical in both editions.
    const words = context === revised ? "I am by birth a Genevese" : passage.readingSample;
    openText(byId("reading").textContent, words);
};
byId("listen").onclick = () => playSample(saved.audiobook);
byId("toggle").onclick = () => {
    if (!audio.paused) audio.pause();
    else if (!audio.src || audio.ended || audio.error || audio.oncanplaythrough) playSample(playing);
    else play();
};
audio.onplay = audio.onpause = () => {
    const label = audio.paused ? "Play sample" : "Pause sample";
    byId("toggle").title = label;
    byId("toggle").setAttribute("aria-label", label);
    byId("glyph").setAttribute("d", audio.paused ? "M6 4 20 12 6 20Z" : "M6 4H10V20H6ZM14 4H18V20H14Z");
};
audio.ontimeupdate = () => {
    if (audio.duration) progress.value = audio.currentTime / audio.duration;
};
if (passage.review) {
    document.querySelector(".note").textContent =
        "Unverified local excerpts · Manually selected times. Check the edition and spoken words.";
}
byId("track").textContent = audioPlace(playing);
showEdition();
