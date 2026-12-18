package voice

import (
	"math"
	"time"

	"github.com/braheezy/shine-mp3/pkg/mp3"
)

// MP3 encodes a WAV for speakers that play nothing else, without needing ffmpeg: 44.1 kHz stereo
// at 128 kbit/s, which every speaker takes.
func MP3(wav []byte, longest time.Duration) ([]byte, error) {
	const rate, frame = 44100, 1152
	x, from, err := decode(wav, longest)
	if err != nil {
		return nil, err
	}
	x = resample(x, from, rate)
	enc := mp3.NewEncoder(rate, 2)
	out := make([]byte, 0, len(x)/rate*16000+4096)
	for len(x) > 0 {
		// The encoder takes whole frames, and reads a short one past its end.
		pcm := make([]int16, 2*frame)
		n := min(frame, len(x))
		for i, v := range x[:n] {
			s := int16(math.Round(float64(max(-1, min(1, v))) * 32767))
			pcm[2*i], pcm[2*i+1] = s, s
		}
		x = x[n:]
		b, size := enc.EncodeBufferInterleaved(pcm)
		out = append(out, b[:size]...)
	}
	return out, nil
}
