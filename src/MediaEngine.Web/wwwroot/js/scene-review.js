// This video never joins the global playback session. Release the clip even on a circuit disconnect.
class ScenePreview extends HTMLElement {
    disconnectedCallback() {
        this.release();
    }

    release() {
        if (!this.url) return;
        this.video.pause();
        this.video.removeAttribute('src');
        this.video.load();
        URL.revokeObjectURL(this.url);
        this.url = null;
    }
}

if (!customElements.get('tuvima-scene')) customElements.define('tuvima-scene', ScenePreview);

export async function play(video, stream) {
    const data = await stream.arrayBuffer();
    if (!video.isConnected) return;
    const owner = video.closest('tuvima-scene');
    owner.release();
    owner.video = video;
    owner.url = URL.createObjectURL(new Blob([data], { type: 'video/mp4' }));
    video.src = owner.url;
    video.hidden = false;
    try {
        await video.play();
    } catch (error) {
        // Native controls remain available on browsers that require a second tap.
        if (error.name !== 'NotAllowedError' && video.isConnected) throw error;
    }
}
