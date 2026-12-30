import { voiceFor, speakLocal, stopSpeech } from './reader-voice.js';

// Check only preinstalled browser models. Unsupported and downloadable pairs stay hidden.
export async function capabilities(source, targets) {
    const translations = [];
    if (globalThis.Translator?.availability && globalThis.Translator?.create) {
        for (const target of targets) {
            if (source === target) continue;
            try {
                const pair = { sourceLanguage: source, targetLanguage: target };
                if (await globalThis.Translator.availability(pair) === 'available') translations.push(target);
            } catch { /* The language or the API is unavailable on this device. */ }
        }
    }
    return { voice: !!voiceFor(source), translations };
}

export async function translate(source, target, text) {
    if (!text?.trim() || text.length > 1000 || !globalThis.Translator) return null;
    const pair = { sourceLanguage: source, targetLanguage: target };
    if (await globalThis.Translator.availability(pair) !== 'available') return null;
    const model = await globalThis.Translator.create(pair);
    try { return await model.translate(text); }
    finally { model.destroy(); }
}

export function pronounce(id, word, language) {
    return speakLocal(id, word, language);
}

export function close(id) { stopSpeech(id); }
