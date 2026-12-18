// Hash the immutable File locally. Reading fixed slices bounds memory even for multi-GB videos.
importScripts('../vendor/js-sha256/sha256.min.js');
self.onmessage = async ({ data: file }) => {
    try {
        const hash = self.sha256.create();
        const step = 4 * 1024 * 1024;
        for (let start = 0; start < file.size; start += step) {
            hash.update(await file.slice(start, start + step).arrayBuffer());
        }
        self.postMessage(hash.hex());
    } catch {
        self.postMessage(null);
    }
};
