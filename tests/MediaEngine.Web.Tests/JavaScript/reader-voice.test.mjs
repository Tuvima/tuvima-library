import test from 'node:test';
import assert from 'node:assert/strict';
import { voiceFor, speakLocal, stopSpeech } from '../../../src/MediaEngine.Web/wwwroot/js/reader-voice.js';

test('speech is local, language-matched and cancellable only by its owner', () => {
    const spoken = [];
    const local = { localService: true, lang: 'fr-FR' };
    const remote = { localService: false, lang: 'en-US', default: true };
    globalThis.speechSynthesis = { getVoices: () => [remote, local],
        speak: item => spoken.push(item), cancel: () => spoken.pop() };
    globalThis.SpeechSynthesisUtterance = class { constructor(text) { this.text = text; } };
    try {
        assert.equal(voiceFor('en'), null);
        assert.equal(speakLocal('book', 'Example', 'en'), false);
        assert.equal(spoken.length, 0);
        assert.equal(speakLocal('book', 'Un livre', 'fr'), true);
        assert.equal(spoken[0].voice, local);
        stopSpeech('other');
        assert.equal(spoken.length, 1);
        stopSpeech('book');
        assert.equal(spoken.length, 0);
    } finally {
        delete globalThis.speechSynthesis;
        delete globalThis.SpeechSynthesisUtterance;
    }
});
