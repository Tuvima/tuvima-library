#import <AVFoundation/AVFoundation.h>

/// Returns nil when the selected track cannot support a processing tap.
AVAudioMix * _Nullable TVMusicMix(AVAssetTrack * _Nonnull track, NSString * _Nonnull preset);
