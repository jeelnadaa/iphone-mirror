# Android stream fixtures

`testsrc-1080x2340.h264`: 4 frames of FFmpeg's `testsrc` pattern at a
phone-like 1080×2340 (the height is not a multiple of 16, so the SPS carries
frame cropping). Encoded as H.264 High, no B-frames, Annex-B, matching what
Android screen encoders send through the scrcpy protocol:

```text
ffmpeg -f lavfi -i testsrc=size=1080x2340:rate=60 -frames:v 4 -c:v libx264 \
  -profile:v high -bf 0 -tune zerolatency -pix_fmt yuv420p \
  -bsf:v h264_mp4toannexb -f h264 testsrc-1080x2340.h264
```
