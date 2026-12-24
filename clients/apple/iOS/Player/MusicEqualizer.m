#import "MusicEqualizer.h"
#import <MediaToolbox/MediaToolbox.h>
#import <math.h>

// Two first-order filters split the PCM into low, middle and high bands. The render callback
// only touches the tap's own state and the supplied buffers. No locks, allocations or UI calls.
typedef struct {
    float low[8], high[8];
    float aLow, aHigh, bass, mids, treble;
    bool supported;
} TVFilter;

static void TVInit(MTAudioProcessingTapRef tap, void *client, void **storage) {
    *storage = client;
}

static void TVFinalize(MTAudioProcessingTapRef tap) {
    free(MTAudioProcessingTapGetStorage(tap));
}

static void TVPrepare(MTAudioProcessingTapRef tap, CMItemCount maxFrames, const AudioStreamBasicDescription *format) {
    TVFilter *filter = MTAudioProcessingTapGetStorage(tap);
    filter->supported = format->mFormatID == kAudioFormatLinearPCM &&
        (format->mFormatFlags & kAudioFormatFlagIsFloat) && format->mBitsPerChannel == 32 &&
        format->mChannelsPerFrame <= 8 && format->mSampleRate > 0;
    if (!filter->supported) return;
    memset(filter->low, 0, sizeof(filter->low));
    memset(filter->high, 0, sizeof(filter->high));
    filter->aLow = 1 - exp(-2 * M_PI * 300 / format->mSampleRate);
    filter->aHigh = 1 - exp(-2 * M_PI * 4000 / format->mSampleRate);
}

static void TVProcess(MTAudioProcessingTapRef tap, CMItemCount frames, MTAudioProcessingTapFlags flags,
                      AudioBufferList *buffers, CMItemCount *written, MTAudioProcessingTapFlags *outputFlags) {
    OSStatus result = MTAudioProcessingTapGetSourceAudio(tap, frames, buffers, outputFlags, NULL, written);
    if (result != noErr) { *written = 0; return; }
    TVFilter *f = MTAudioProcessingTapGetStorage(tap);
    if (!f->supported || *written <= 0) return;
    UInt32 base = 0;
    for (UInt32 b = 0; b < buffers->mNumberBuffers; b++) {
        AudioBuffer buffer = buffers->mBuffers[b];
        UInt32 n = buffer.mNumberChannels;
        if (!buffer.mData || n == 0 || n > 8 - base || *written > buffer.mDataByteSize / sizeof(float) / n) return;
        float *samples = buffer.mData;
        for (CMItemCount i = 0; i < *written; i++) {
            for (UInt32 c = base; c < base + n; c++) {
                float x = *samples;
                f->low[c] += f->aLow * (x - f->low[c]);
                f->high[c] += f->aHigh * (x - f->high[c]);
                float y = f->low[c] * f->bass + (f->high[c] - f->low[c]) * f->mids + (x - f->high[c]) * f->treble;
                *samples++ = fminf(1, fmaxf(-1, y));
            }
        }
        base += n;
    }
}

AVAudioMix *TVMusicMix(AVAssetTrack *track, NSString *preset) {
    TVFilter *filter = calloc(1, sizeof(TVFilter));
    if (!filter) return nil;
    // Only cuts, never a boost. -4 dB at the attenuated end of each preset.
    filter->bass = [preset isEqualToString:@"Warm"] ? 1 : 0.631f;
    filter->mids = 1;
    filter->treble = [preset isEqualToString:@"Bright"] ? 1 : 0.631f;
    MTAudioProcessingTapCallbacks callbacks = {
        kMTAudioProcessingTapCallbacksVersion_0, filter, TVInit, TVFinalize, TVPrepare, NULL, TVProcess
    };
    MTAudioProcessingTapRef tap = NULL;
    if (MTAudioProcessingTapCreate(kCFAllocatorDefault, &callbacks,
                                  kMTAudioProcessingTapCreationFlag_PostEffects, &tap) != noErr) {
        free(filter);
        return nil;
    }
    AVMutableAudioMixInputParameters *input = [AVMutableAudioMixInputParameters audioMixInputParametersWithTrack:track];
    input.audioTapProcessor = tap;
    CFRelease(tap);
    AVMutableAudioMix *mix = [AVMutableAudioMix audioMix];
    mix.inputParameters = @[input];
    return mix;
}
