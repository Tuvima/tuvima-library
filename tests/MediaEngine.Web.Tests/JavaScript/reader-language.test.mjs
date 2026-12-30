import test from 'node:test';
import assert from 'node:assert/strict';
import { capabilities, translate } from '../../../src/MediaEngine.Web/wwwroot/js/reader-language.js';

test('translation uses only already installed models, rechecks availability and disposes the model', async () => {
    let installed = true, opened = 0, destroyed = 0;
    globalThis.Translator = {
        availability: async pair => pair.targetLanguage === 'fr' && installed ? 'available' : 'downloadable',
        create: async () => {
            opened++;
            return { translate: async () => 'livre', destroy: () => destroyed++ };
        }
    };
    try {
        assert.deepEqual((await capabilities('en', ['en', 'de', 'fr'])).translations, ['fr']);
        assert.equal(await translate('en', 'fr', 'book'), 'livre');
        installed = false;
        assert.equal(await translate('en', 'fr', 'book'), null);
        assert.equal(opened, 1);
        assert.equal(destroyed, 1);
    } finally { delete globalThis.Translator; }
});
