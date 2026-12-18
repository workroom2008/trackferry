// Package outside fetches audio from an address somebody else gave. This machine stands inside a
// home network, so it must not be talked into opening what only the home can reach: every
// connection, also after a redirect, is checked by the address it really goes to.
package outside

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"slices"
	"strings"
	"syscall"
	"time"

	"trackferry/internal/audio"
)

var (
	ErrURL      = errors.New("地址要以 http:// 或 https:// 开头")
	ErrPrivate  = errors.New("这是内网地址，需要管理员先加进允许的内网地址")
	ErrNotAudio = errors.New("这个地址给的不是能识别的音频")
	ErrTooBig   = errors.New("插播的音频太大，最多 8 MB")
	ErrReach    = errors.New("连不上这个地址")
)

// StatusError is an answer other than the audio.
type StatusError int

func (e StatusError) Error() string {
	return fmt.Sprintf("对方返回 HTTP %d，没有给音频", int(e))
}

// MaxClip is the most a clip that is played over a song may weigh.
const MaxClip = 8 << 20

const userAgent = "TrackFerry"

// carrier addresses are handed out inside a provider's or a Tailscale network; nat64 hides an
// IPv4 address, private ones too.
var (
	carrier = netip.MustParsePrefix("100.64.0.0/10")
	nat64   = netip.MustParsePrefix("64:ff9b::/96")
	zero    = netip.MustParsePrefix("0.0.0.0/8")
)

// class tells who can reach an address: anybody, the home, or only this machine.
type class int

const (
	public class = iota
	home
	never
)

func classify(ip netip.Addr) class {
	ip = ip.Unmap()
	if nat64.Contains(ip) {
		b := ip.As16()
		ip = netip.AddrFrom4([4]byte(b[12:]))
	}
	switch {
	case ip.IsLoopback(), ip.IsUnspecified(), ip.IsMulticast(), ip.IsLinkLocalUnicast(), zero.Contains(ip), ip == netip.AddrFrom4([4]byte{255, 255, 255, 255}):
		return never
	case ip.IsPrivate(), carrier.Contains(ip):
		return home
	}
	return public
}

// Host brings an allowed address to the form host:port, the port spelled out.
func Host(raw string) (string, error) {
	raw = strings.TrimSpace(raw)
	if !strings.Contains(raw, "://") {
		raw = "http://" + raw
	}
	u, err := url.Parse(raw)
	if err != nil || u.Scheme != "http" && u.Scheme != "https" || u.Hostname() == "" || u.User != nil {
		return "", fmt.Errorf("“%.80s” 不是有效的地址，写成 192.168.1.10:8080 这样", strings.TrimPrefix(raw, "http://"))
	}
	if ip, err := netip.ParseAddr(u.Hostname()); err == nil && classify(ip) == never {
		return "", errors.New("127.0.0.1 这类本机地址不能加，请填这台机器在局域网里的地址")
	}
	return hostPort(u), nil
}

func hostPort(u *url.URL) string {
	port := u.Port()
	if port == "" {
		port = "80"
		if u.Scheme == "https" {
			port = "443"
		}
	}
	return strings.ToLower(net.JoinHostPort(strings.TrimSuffix(u.Hostname(), "."), port))
}

// Fetcher opens addresses from outside. Allowed lists the home's host:ports that may be opened.
type Fetcher struct{ client *http.Client }

// New returns a Fetcher. allowed is asked for each connection, and near, when given, whether an
// address at home may be opened whatever the port.
func New(allowed func(hostPort string) bool, near ...func(netip.Addr) bool) *Fetcher {
	return newWith(allowed, classify, near...)
}

func newWith(allowed func(string) bool, classify func(netip.Addr) class, near ...func(netip.Addr) bool) *Fetcher {
	dial := func(ctx context.Context, network, addr string) (net.Conn, error) {
		ok := allowed != nil && allowed(strings.ToLower(addr))
		d := &net.Dialer{Timeout: 5 * time.Second, Control: func(_, real string, _ syscall.RawConn) error {
			ap, err := netip.ParseAddrPort(real)
			if err != nil {
				return err
			}
			switch classify(ap.Addr()) {
			case public:
				return nil
			case home:
				if ok || slices.ContainsFunc(near, func(f func(netip.Addr) bool) bool { return f(ap.Addr().Unmap()) }) {
					return nil
				}
			}
			return ErrPrivate
		}}
		return d.DialContext(ctx, network, addr)
	}
	// No Proxy: a proxy would do the connecting, and nothing could be checked.
	tr := &http.Transport{DialContext: dial, TLSHandshakeTimeout: 5 * time.Second, ResponseHeaderTimeout: 10 * time.Second,
		MaxIdleConnsPerHost: 2, IdleConnTimeout: time.Minute, ForceAttemptHTTP2: true}
	return &Fetcher{&http.Client{Transport: tr, CheckRedirect: func(req *http.Request, via []*http.Request) error {
		if len(via) > 5 {
			return errors.New("too many redirects")
		}
		if req.URL.Scheme != "http" && req.URL.Scheme != "https" {
			return ErrURL
		}
		req.Header.Del("Referer") // it would carry the first address, and what is in it, to another host
		return nil
	}}}
}

// Check tells whether an address has a form that can be opened.
func Check(raw string) error {
	u, err := url.Parse(raw)
	if err != nil || u.Scheme != "http" && u.Scheme != "https" || u.Hostname() == "" || len(raw) > 4096 {
		return ErrURL
	}
	return nil
}

// Open asks for an address. What comes back is 200 or 206 and no web page. Errors do not repeat
// the address: it may carry a key.
func (f *Fetcher) Open(ctx context.Context, raw, rng string) (*http.Response, error) {
	if err := Check(raw); err != nil {
		return nil, err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, raw, nil)
	if err != nil {
		return nil, ErrURL
	}
	req.Header.Set("User-Agent", userAgent)
	req.Header.Set("Accept", "audio/*,*/*;q=0.5")
	req.Header.Set("Accept-Encoding", "identity")
	if rng != "" {
		req.Header.Set("Range", rng)
	}
	resp, err := f.client.Do(req)
	switch {
	case ctx.Err() != nil:
		if err == nil {
			resp.Body.Close()
		}
		return nil, ctx.Err()
	case errors.Is(err, ErrPrivate):
		return nil, ErrPrivate
	case errors.Is(err, ErrURL):
		return nil, ErrURL
	case err != nil:
		return nil, ErrReach
	}
	if resp.StatusCode != http.StatusOK && resp.StatusCode != http.StatusPartialContent {
		resp.Body.Close()
		return nil, StatusError(resp.StatusCode)
	}
	if t := strings.ToLower(resp.Header.Get("Content-Type")); strings.HasPrefix(t, "text/") || strings.Contains(t, "json") || strings.Contains(t, "mpegurl") {
		resp.Body.Close()
		return nil, ErrNotAudio
	}
	return resp, nil
}

// Info is what an address holds.
type Info struct {
	Format   string // mp3, flac, wav, m4a, aac or ogg
	Duration time.Duration
	Size     int64 // 0: not said
}

// Look reads the beginning of what an address holds.
func (f *Fetcher) Look(ctx context.Context, raw string) (Info, error) {
	const first = 256 << 10
	resp, err := f.Open(ctx, raw, fmt.Sprintf("bytes=0-%d", first-1))
	if err != nil {
		return Info{}, err
	}
	defer resp.Body.Close()
	// Radio and music made as it is heard arrive no faster than they play: a little has to do.
	most := int64(first)
	if resp.ContentLength <= 0 {
		most = 16 << 10
	}
	b, err := io.ReadAll(io.LimitReader(resp.Body, most))
	// A live stream comes no faster than it plays: what came is enough. A file that says its
	// length and breaks off would break off on the speaker too.
	if err != nil && (len(b) == 0 || resp.ContentLength > 0) {
		return Info{}, ErrReach
	}
	in := Info{Format: format(b), Size: max(0, resp.ContentLength)}
	if resp.StatusCode == http.StatusPartialContent {
		in.Size = 0
		if _, total, ok := strings.Cut(resp.Header.Get("Content-Range"), "/"); ok {
			fmt.Sscan(total, &in.Size)
		}
	}
	if in.Format == "" {
		return Info{}, ErrNotAudio
	}
	if in.Size > 0 || in.Format == "flac" { // only FLAC says it itself
		in.Duration = length(b, in)
	}
	return in, nil
}

// Inspect tells what a whole recording is.
func Inspect(b []byte) (Info, error) {
	in := Info{Format: format(b), Size: int64(len(b))}
	if in.Format == "" {
		return Info{}, ErrNotAudio
	}
	in.Duration = length(b, in)
	return in, nil
}

// Clip fetches a whole short recording.
func (f *Fetcher) Clip(ctx context.Context, raw string) ([]byte, Info, error) {
	resp, err := f.Open(ctx, raw, "")
	if err != nil {
		return nil, Info{}, err
	}
	defer resp.Body.Close()
	if resp.ContentLength > MaxClip {
		return nil, Info{}, ErrTooBig
	}
	b, err := io.ReadAll(io.LimitReader(resp.Body, MaxClip+1))
	switch {
	case ctx.Err() != nil:
		return nil, Info{}, ctx.Err()
	case err != nil:
		return nil, Info{}, ErrReach
	case len(b) > MaxClip:
		return nil, Info{}, ErrTooBig
	}
	in, err := Inspect(b)
	if err != nil {
		return nil, Info{}, err
	}
	return b, in, nil
}

func length(b []byte, in Info) time.Duration {
	if in.Format == "mp3" {
		skip := int64(0)
		if len(b) > 10 && string(b[:3]) == "ID3" {
			skip = 10 + int64(b[6]&0x7f)<<21 + int64(b[7]&0x7f)<<14 + int64(b[8]&0x7f)<<7 + int64(b[9]&0x7f)
		}
		if skip >= int64(len(b)) || in.Size <= skip {
			return 0 // a cover larger than what was read
		}
		return audio.MP3Info(b[skip:], in.Size-skip).Duration
	}
	m, err := audio.ReadMeta(bytes.NewReader(b), "."+in.Format, max(in.Size, int64(len(b))))
	if err != nil {
		return 0
	}
	return m.Duration
}

// format goes by the bytes: servers call audio all sorts of things.
func format(b []byte) string {
	switch {
	case len(b) < 12:
		return ""
	case string(b[:4]) == "fLaC":
		return "flac"
	case string(b[:4]) == "RIFF" && string(b[8:12]) == "WAVE":
		return "wav"
	case string(b[4:8]) == "ftyp":
		return "m4a"
	case string(b[:4]) == "OggS":
		return "ogg"
	case string(b[:3]) == "ID3":
		return "mp3"
	case b[0] == 0xff && b[1]&0xf6 == 0xf0:
		return "aac"
	}
	for i := 0; i+1 < min(len(b), 4096); i++ { // some streams begin within a frame
		if b[i] == 0xff && b[i+1]&0xe0 == 0xe0 && b[i+1]&0x06 == 0x02 {
			if audio.MP3Info(b[i:], int64(len(b))).Kbps > 0 {
				return "mp3"
			}
		}
	}
	return ""
}
