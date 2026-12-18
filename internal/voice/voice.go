// Package voice turns a recording from a phone or a computer into what speakers play: one
// format, an even loudness, a chime before it and silence after it.
package voice

import (
	"encoding/binary"
	"errors"
	"math"
	"time"
)

const (
	// Rate is what every recording is brought to: plenty for speech, and what speakers are known to take.
	Rate = 24000
	// Longest is the longest recording taken.
	Longest = 60 * time.Second
	// MaxBytes bounds an upload: Longest of 48 kHz stereo in 16 bits, and some headers.
	MaxBytes = 12 << 20

	shortest = 300 * time.Millisecond
	lead     = 250 * time.Millisecond // some speakers swallow the first moment
	gap      = 140 * time.Millisecond
	// tail is silence a speaker that started late runs into, instead of being stopped mid-word.
	tail = 1600 * time.Millisecond
)

var (
	ErrFormat = errors.New("录音格式不对，需要 16 位或 32 位浮点的 WAV")
	ErrShort  = errors.New("录音太短了，按住说完再松手")
	ErrLong   = errors.New("一次最多录 60 秒")
	ErrSilent = errors.New("没录到声音，检查一下麦克风")
)

// Clip is a recording ready for speakers.
type Clip struct {
	WAV    []byte
	Spoken time.Duration // the recording itself
	Length time.Duration // with the chime and the silence around it
}

// Prepare makes a Clip of an uploaded WAV.
func Prepare(b []byte, chime bool) (Clip, error) {
	x, rate, err := decode(b, Longest+time.Second)
	if err != nil {
		return Clip{}, err
	}
	spoken := samples(len(x), rate)
	switch {
	case spoken < shortest:
		return Clip{}, ErrShort
	case spoken > Longest+time.Second:
		return Clip{}, ErrLong
	}
	x = resample(x, rate, Rate)
	if !level(x) {
		return Clip{}, ErrSilent
	}
	fade(x, Rate/100)
	out := make([]float32, count(lead), len(x)+count(lead+gap+tail)+Rate)
	if chime {
		out = append(out, bell()...)
		out = append(out, make([]float32, count(gap))...)
	}
	out = append(out, x...)
	out = append(out, make([]float32, count(tail))...)
	return Clip{WAV: encode(out), Spoken: spoken, Length: samples(len(out), Rate)}, nil
}

func count(d time.Duration) int { return int(d * Rate / time.Second) }

func samples(n, rate int) time.Duration {
	return time.Duration(n) * time.Second / time.Duration(rate)
}

// decode reads a WAV as one channel.
func decode(b []byte, longest time.Duration) ([]float32, int, error) {
	le := binary.LittleEndian
	if len(b) < 12 || string(b[:4]) != "RIFF" || string(b[8:12]) != "WAVE" {
		return nil, 0, ErrFormat
	}
	var kind, channels, bits, rate int
	for p := 12; p+8 <= len(b); {
		n, body := int64(le.Uint32(b[p+4:])), b[p+8:]
		// A recorder that streams does not know the length of its data yet.
		n = min(n, int64(len(body)))
		switch string(b[p : p+4]) {
		case "fmt ":
			if n < 16 {
				return nil, 0, ErrFormat
			}
			kind, channels, rate, bits = int(le.Uint16(body)), int(le.Uint16(body[2:])), int(le.Uint32(body[4:])), int(le.Uint16(body[14:]))
			if kind == 0xfffe && n >= 26 { // extensible: the real kind begins its GUID
				kind = int(le.Uint16(body[24:]))
			}
		case "data":
			float := kind == 3 && bits == 32
			if !float && !(kind == 1 && bits == 16) || channels < 1 || channels > 2 || rate < 8000 || rate > 96000 {
				return nil, 0, ErrFormat
			}
			width := bits / 8
			frame := width * channels
			if n/int64(frame) > int64(rate)*int64(longest/time.Second) {
				return nil, 0, ErrLong
			}
			out := make([]float32, int(n)/frame)
			for i := range out {
				var sum float32
				for c := range channels {
					s := body[i*frame+c*width:]
					if float {
						v := math.Float32frombits(le.Uint32(s))
						if v != v || v > 4 || v < -4 {
							v = 0
						}
						sum += v
					} else {
						sum += float32(int16(le.Uint16(s))) / 32768
					}
				}
				out[i] = sum / float32(channels)
			}
			return out, rate, nil
		}
		p += 8 + int(n+n&1)
	}
	return nil, 0, ErrFormat
}

func encode(x []float32) []byte {
	le := binary.LittleEndian
	b := make([]byte, 44+2*len(x))
	copy(b, "RIFF")
	le.PutUint32(b[4:], uint32(len(b)-8))
	copy(b[8:], "WAVEfmt ")
	le.PutUint32(b[16:], 16)
	le.PutUint16(b[20:], 1)
	le.PutUint16(b[22:], 1)
	le.PutUint32(b[24:], Rate)
	le.PutUint32(b[28:], Rate*2)
	le.PutUint16(b[32:], 2)
	le.PutUint16(b[34:], 16)
	copy(b[36:], "data")
	le.PutUint32(b[40:], uint32(2*len(x)))
	for i, v := range x {
		le.PutUint16(b[44+2*i:], uint16(int16(math.Round(float64(max(-1, min(1, v)))*32767))))
	}
	return b
}

// resample brings a signal from one rate to another with a windowed sinc, so that what the new
// one cannot hold is removed rather than folded back as a hiss.
func resample(x []float32, rate, to int) []float32 {
	if rate == to {
		return x
	}
	const wings, phases = 16, 256
	step := float64(rate) / float64(to)
	cut := min(1, 1/step) * 0.94 // of the input's bandwidth
	half := int(math.Ceil(wings / cut))
	// The kernel between two input samples, in steps of 1/phases.
	table := make([][]float32, phases+1)
	for p := range table {
		k := make([]float32, 2*half)
		sum := 0.0
		for i := range k {
			t := float64(i-half+1) - float64(p)/phases
			v := 0.0
			if w := t / float64(half); w > -1 && w < 1 {
				v = cut * sinc(cut*t) * (0.5 + 0.5*math.Cos(math.Pi*w))
			}
			k[i] = float32(v)
			sum += v
		}
		for i := range k {
			k[i] /= float32(sum)
		}
		table[p] = k
	}
	out := make([]float32, int(float64(len(x))/step))
	for n := range out {
		at := float64(n) * step
		i := int(at)
		k := table[int((at-float64(i))*phases+0.5)]
		var v float32
		for j, w := range k {
			if at := i + j - half + 1; at >= 0 && at < len(x) {
				v += w * x[at]
			}
		}
		out[n] = v
	}
	return out
}

func sinc(x float64) float64 {
	if x == 0 {
		return 1
	}
	return math.Sin(math.Pi*x) / (math.Pi * x)
}

// level takes the rumble out and brings speech to an even loudness, whether the phone was held
// close or far away. It reports false when there is nothing to hear.
func level(x []float32) bool {
	const keep = 0.9785 // a high-pass at about 80 Hz
	var in, out float32
	for i, v := range x {
		out = keep * (out + v - in)
		in, x[i] = v, out
	}
	// Loudness is measured where somebody speaks, not over the pauses.
	const frame = Rate / 50
	var loud, powers = 0.0, []float64{}
	for i := 0; i+frame <= len(x); i += frame {
		sum := 0.0
		for _, v := range x[i : i+frame] {
			sum += float64(v) * float64(v)
		}
		p := sum / frame
		powers = append(powers, p)
		loud = max(loud, p)
	}
	if loud < 1e-6 { // −60 dB at its loudest
		return false
	}
	sum, n := 0.0, 0
	for _, p := range powers {
		if p > loud/100 {
			sum, n = sum+p, n+1
		}
	}
	gain := float32(max(0.15, min(10, 0.14/math.Sqrt(sum/float64(n)))))
	for i, v := range x {
		x[i] = limit(v * gain)
	}
	return true
}

// limit bends what would clip.
func limit(v float32) float32 {
	const knee = 0.7
	a := float32(math.Abs(float64(v)))
	if a <= knee {
		return v
	}
	a = knee + (1-knee)*float32(math.Tanh(float64((a-knee)/(1-knee))))*0.98
	return float32(math.Copysign(float64(a), float64(v)))
}

func fade(x []float32, n int) {
	n = min(n, len(x)/2)
	for i := range n {
		g := float32(i) / float32(n)
		x[i] *= g
		x[len(x)-1-i] *= g
	}
}

// bell is two soft notes: somebody is about to speak.
func bell() []float32 {
	out := make([]float32, count(820*time.Millisecond))
	for _, note := range []struct{ at, hz float64 }{{0, 783.99}, {0.2, 1046.5}} {
		for i := int(note.at * Rate); i < len(out); i++ {
			t := float64(i)/Rate - note.at
			env := math.Min(1, t/0.006) * math.Exp(-t*6.5)
			v := math.Sin(2*math.Pi*note.hz*t) + 0.28*math.Sin(4*math.Pi*note.hz*t)*math.Exp(-t*9)
			out[i] += float32(0.17 * env * v)
		}
	}
	fadeOut := out[len(out)-Rate/50:]
	for i := range fadeOut {
		fadeOut[i] *= 1 - float32(i)/float32(len(fadeOut))
	}
	return out
}
