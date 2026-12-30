// The browser can expose remote voices. Never send Library text to one of them.
let current;

export function voiceFor(language, engine = globalThis.speechSynthesis) {
    const wanted = (language || '').toLowerCase().split('-')[0];
    const voices = engine?.getVoices?.().filter(v => v.localService === true) ?? [];
    return voices.find(v => v.lang?.toLowerCase().split('-')[0] === wanted) ??
        (wanted ? null : voices.find(v => v.default) ?? voices[0] ?? null);
}

export function stopSpeech(owner) {
    if (!current || current.owner !== owner) return;
    const previous = current;
    current = null;
    previous.utterance.onend = previous.utterance.onerror = null;
    globalThis.speechSynthesis.cancel();
    previous.finished?.();
}

export function speakLocal(owner, text, language, finished) {
    const voice = voiceFor(language);
    if (!voice || !globalThis.SpeechSynthesisUtterance || !text?.trim() || text.length > 16000) return false;
    if (current) stopSpeech(current.owner);
    const utterance = new SpeechSynthesisUtterance(text.trim());
    utterance.voice = voice;
    utterance.lang = voice.lang;
    current = { owner, utterance, finished };
    utterance.onend = utterance.onerror = () => {
        if (current?.utterance !== utterance) return;
        current = null;
        finished?.();
    };
    try {
        globalThis.speechSynthesis.speak(utterance);
        return true;
    } catch {
        current = null;
        return false;
    }
}

if (typeof document !== 'undefined') document.addEventListener('visibilitychange', () => {
    if (document.hidden && current) stopSpeech(current.owner);
});
