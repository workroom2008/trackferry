package api

import (
	"cmp"
	"context"
	"errors"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"slices"
	"strconv"
	"strings"
	"time"

	"trackferry/internal/home"
	"trackferry/internal/library"
	"trackferry/internal/lists"
	"trackferry/internal/online"
	"trackferry/internal/outside"
	"trackferry/internal/store"
	"trackferry/internal/takeover"
)

// What Home Assistant may do beyond the buttons: look through the library, play from it, and have
// something said or heard on the speakers. All of it needs the endpoint's own token.

const (
	haOwner = int64(-2) // nobody's account
	haMost  = 1000      // rows of one page of the library
	sayMost = 300       // characters spoken in one go
)

// haNode is a row of the library as Home Assistant shows it.
type haNode struct {
	ID       string   `json:"id"`
	Kind     string   `json:"kind"` // root | folder | playlist | album | artist | track
	Title    string   `json:"title"`
	Subtitle string   `json:"subtitle,omitempty"`
	Cover    string   `json:"cover,omitempty"` // path below the service address
	Duration int64    `json:"duration_ms,omitempty"`
	Play     bool     `json:"can_play"`
	Open     bool     `json:"can_open"`
	Total    int      `json:"total,omitempty"` // of its rows, when not all are here
	Children []haNode `json:"children,omitempty"`
}

// haRef names something to open or play: "kind:value", and the song of it to begin with.
type haRef struct {
	kind, value   string
	ref           string // a song of a list
	track         int64  // a song of the library
	title, artist string // of an online song, to find it elsewhere
}

func (x haRef) String() string {
	out := x.kind
	if x.value != "" {
		out += ":" + url.QueryEscape(x.value)
	}
	q := url.Values{}
	for k, v := range map[string]string{"ref": x.ref, "title": x.title, "artist": x.artist} {
		if v != "" {
			q.Set(k, v)
		}
	}
	if x.track != 0 {
		q.Set("track", strconv.FormatInt(x.track, 10))
	}
	if len(q) > 0 {
		out += "?" + q.Encode()
	}
	return out
}

func parseHARef(id string) (x haRef, ok bool) {
	head, tail, _ := strings.Cut(id, "?")
	kind, value, _ := strings.Cut(head, ":")
	v, err := url.QueryUnescape(value)
	q, qerr := url.ParseQuery(tail)
	if err != nil || qerr != nil || len(id) > 4096 {
		return x, false
	}
	x = haRef{kind: kind, value: v, ref: q.Get("ref"), title: q.Get("title"), artist: q.Get("artist")}
	if t := q.Get("track"); t != "" {
		if x.track, err = strconv.ParseInt(t, 10, 64); err != nil {
			return x, false
		}
	}
	return x, true
}

func haCover(id string) string {
	if id == "" {
		return ""
	}
	return "/api/ha/cover/" + url.PathEscape(id)
}

func (x haRef) song(t store.TrackRow) haNode {
	x.track = t.ID
	return haNode{ID: x.String(), Kind: "track", Title: cmp.Or(t.Title, "未知歌曲"), Subtitle: t.Artist, Cover: haCover(t.Cover), Duration: t.DurationMS, Play: true}
}

func haAlbum(id, name, artist, cover string) haNode {
	return haNode{ID: haRef{kind: "album", value: id}.String(), Kind: "album", Title: name, Subtitle: artist, Cover: haCover(cover), Play: true, Open: true}
}

func haArtist(name, cover string) haNode {
	return haNode{ID: haRef{kind: "artist", value: name}.String(), Kind: "artist", Title: name, Cover: haCover(cover), Play: true, Open: true}
}

func haList(l lists.List) haNode {
	// What a server calls a cover of a list is not always one of the covers here.
	return haNode{ID: haRef{kind: "playlist", value: l.ID}.String(), Kind: "playlist", Title: l.Title(), Play: true, Open: true}
}

var haRoot = []haNode{
	{ID: "favorites", Kind: "playlist", Title: "我的收藏", Play: true, Open: true},
	{ID: "playlists", Kind: "folder", Title: "歌单", Open: true},
	{ID: "albums", Kind: "folder", Title: "专辑", Open: true},
	{ID: "artists", Kind: "folder", Title: "歌手", Open: true},
	{ID: "tracks", Kind: "folder", Title: "最近加入的歌", Open: true},
	{ID: "charts", Kind: "folder", Title: "榜单", Open: true},
	{ID: "library_random", Kind: "playlist", Title: "随机播放曲库", Play: true},
}

// haPages reads the pages of a catalogue up to the most that is sent.
func haPages[T any](read func(page int) (items []T, pages, total int), row func(T) haNode) (out []haNode, total int) {
	for page := 1; len(out) < haMost; page++ {
		items, pages, n := read(page)
		total = n
		for _, x := range items {
			if len(out) < haMost {
				out = append(out, row(x))
			}
		}
		if page >= pages {
			break
		}
	}
	return out, total
}

// haBrowse is one level of the library: ?id= what to open, nothing for the top.
func (s *Server) haBrowse(w http.ResponseWriter, r *http.Request) {
	at, ok := parseHARef(r.URL.Query().Get("id"))
	if !ok {
		writeError(w, http.StatusBadRequest, "bad_id", "不知道要打开什么")
		return
	}
	node, rows := haNode{ID: at.String(), Open: true}, []haNode{}
	for _, x := range haRoot {
		if x.ID == at.kind {
			node = x
		}
	}
	switch at.kind {
	case "":
		node = haNode{Kind: "root", Title: "TrackFerry", Open: true}
		for _, x := range haRoot {
			if s.Lists != nil || x.ID != "playlists" && x.ID != "charts" {
				rows = append(rows, x)
			}
		}
	case "favorites", "playlist":
		if !s.hasLists(w) {
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
		defer cancel()
		l, es, ok := s.listOf(ctx, w, cmp.Or(at.value, at.kind))
		if !ok {
			return
		}
		if at.kind == "playlist" {
			node = haList(l)
		}
		for _, e := range es {
			x := haRef{kind: at.kind, value: at.value, ref: e.Ref}
			switch {
			case e.State == lists.StateLibrary && e.Track != nil:
				one := x.song(*e.Track)
				one.ID = x.String()
				rows = append(rows, one)
			case e.State == lists.StateOnline && e.Key != "":
				rows = append(rows, haNode{ID: x.String(), Kind: "track", Title: e.Title, Subtitle: e.Artist, Cover: haCover(e.Cover), Duration: e.DurationMS, Play: true})
			}
		}
		if node.Cover == "" && len(rows) > 0 {
			node.Cover = rows[0].Cover
		}
	case "playlists":
		if !s.hasLists(w) {
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
		defer cancel()
		all, err := s.Lists.Playlists(ctx)
		if err != nil {
			listError(w, err)
			return
		}
		for _, l := range all {
			rows = append(rows, haList(l))
		}
	case "charts":
		for _, c := range online.Charts() {
			rows = append(rows, haNode{ID: haRef{kind: "playlist", value: lists.ChartID(c.Platform, c.Key)}.String(), Kind: "playlist", Title: online.PlatformName(c.Platform) + c.Title, Play: true, Open: true})
		}
	case "albums":
		rows, node.Total = haPages(func(p int) ([]library.Album, int, int) {
			c := s.Library.CatalogAlbums(p, "")
			return c.Items, c.Pages, c.Total
		}, func(a library.Album) haNode { return haAlbum(a.ID, a.Name, a.Artist, a.Cover) })
	case "artists":
		rows, node.Total = haPages(func(p int) ([]library.Artist, int, int) {
			c := s.Library.CatalogArtists(p, "")
			return c.Items, c.Pages, c.Total
		}, func(a library.Artist) haNode { return haArtist(a.Name, a.Cover) })
	case "tracks":
		c := s.Library.CatalogTracks(1, 200, "")
		node.Total = c.Total
		for _, t := range c.Items {
			rows = append(rows, haRef{kind: "track"}.song(t))
		}
	case "album":
		a, ts := s.Library.AlbumTracks(at.value)
		if a.ID == "" {
			writeError(w, http.StatusNotFound, "no_album", "曲库里没有这张专辑")
			return
		}
		if s.Lists != nil && s.Lists.PlaylistListening(r.Context(), lists.AlbumKey(a.ID)).ByTitle {
			library.ByTitle(ts)
		}
		node = haAlbum(a.ID, a.Name, a.Artist, a.Cover)
		for _, t := range ts {
			rows = append(rows, haRef{kind: "album", value: a.ID}.song(t))
		}
	case "artist":
		ts := s.Library.ArtistTracks(at.value, haMost)
		if len(ts) == 0 {
			writeError(w, http.StatusNotFound, "no_artist", "曲库里没有这位歌手的歌")
			return
		}
		node = haArtist(at.value, ts[0].Cover)
		for _, t := range ts {
			rows = append(rows, haRef{kind: "artist", value: at.value}.song(t))
		}
	default:
		writeError(w, http.StatusNotFound, "not_found", "这一项打不开")
		return
	}
	if len(rows) > haMost {
		node.Total, rows = len(rows), rows[:haMost]
	}
	node.Children = rows
	writeJSON(w, http.StatusOK, node)
}

// haSearch looks in the library, the lists and, with online=1, on the platforms.
func (s *Server) haSearch(w http.ResponseWriter, r *http.Request) {
	q := strings.TrimSpace(r.URL.Query().Get("q"))
	if q == "" || len([]rune(q)) > 100 {
		writeError(w, http.StatusBadRequest, "bad_text", "搜索词要在 1 到 100 字之间")
		return
	}
	tracks, rest := []haNode{}, []haNode{}
	for _, m := range s.Library.Find(q, 50) {
		tracks = append(tracks, haRef{kind: "track"}.song(m.TrackRow))
	}
	artists, albums := s.Library.FindNamed(q, 20)
	for _, a := range artists {
		rest = append(rest, haArtist(a.Name, a.Cover))
	}
	for _, a := range albums {
		rest = append(rest, haAlbum(a.ID, a.Name, a.Artist, a.Cover))
	}
	if s.Lists != nil {
		ctx, cancel := context.WithTimeout(r.Context(), 5*time.Second)
		if all, err := s.Lists.Playlists(ctx); err == nil {
			for _, l := range all {
				if strings.Contains(strings.ToLower(l.Title()), strings.ToLower(q)) {
					rest = append(rest, haList(l))
				}
			}
		}
		cancel()
	}
	if r.URL.Query().Get("online") == "1" && s.Router != nil && s.Router.Online != nil {
		ctx, cancel := context.WithTimeout(r.Context(), 8*time.Second)
		songs, _ := s.Router.Online.Search(online.WithPage(ctx, 1, searchPage), q)
		cancel()
		for _, c := range songs {
			if _, dead := s.Router.Online.Dead(c.Key, "", ""); dead || c.Key == "" || len(tracks) >= 100 {
				continue
			}
			tracks = append(tracks, haNode{ID: haRef{kind: "online", value: c.Key, title: c.Title, artist: c.Artist}.String(), Kind: "track",
				Title: c.Title, Subtitle: c.Artist + " · " + online.PlatformName(c.Source), Cover: haCover(c.Cover), Duration: c.DurationMS, Play: true})
		}
	}
	writeJSON(w, http.StatusOK, map[string]any{"results": append(tracks, rest...)})
}

// haPlay plays a row of the library (id), what a sentence asks for (text), or an address (url).
func (s *Server) haPlay(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID    string `json:"id"`
		Text  string `json:"text"`
		URL   string `json:"url"`
		Title string `json:"title"` // of the address
		Next  bool   `json:"next"`  // after the song that is on; single songs only
		Last  bool   `json:"last"`  // at the end of the queue; songs of the library only
	}
	if !readJSON(w, r, &req) {
		return
	}
	given := 0
	for _, v := range []string{req.ID, req.Text, req.URL} {
		if strings.TrimSpace(v) != "" {
			given++
		}
	}
	if given != 1 {
		writeError(w, http.StatusBadRequest, "bad_request", "id、text、url 要写且只写一个")
		return
	}
	if (req.Next || req.Last) && req.ID == "" {
		writeError(w, http.StatusBadRequest, "bad_source", "只有单首歌可以排队")
		return
	}
	if req.URL != "" {
		s.haPlayURL(w, r, req.URL, req.Title)
		return
	}
	d, ok := s.target(w, r)
	if !ok {
		return
	}
	if s.Dispatcher == nil {
		writeError(w, http.StatusServiceUnavailable, "unavailable", "这个版本不能点播")
		return
	}
	if req.Text != "" {
		if len([]rune(req.Text)) > 100 {
			writeError(w, http.StatusBadRequest, "bad_text", "说一句点歌的话，100 字以内")
			return
		}
		run, err := s.Dispatcher.Ask(r.Context(), d, strings.TrimSpace(req.Text))
		if err != nil {
			writeError(w, http.StatusConflict, "no_audio", err.Error())
			return
		}
		run.DeviceName = firstNonEmpty(d.Alias, d.Name)
		s.Home.Look(d.DeviceID)
		writeJSON(w, http.StatusAccepted, run)
		return
	}
	x, ok := parseHARef(req.ID)
	p := playRequest{Source: x.kind, ID: x.value, Ref: x.ref, Track: x.track, Title: x.title, Artist: x.artist, Next: req.Next, Last: req.Last}
	switch {
	case !ok:
		p.Source = ""
	case x.kind == "artist":
		p.ID, p.Name = "", x.value
	}
	if (p.Next || p.Last) && p.Track != 0 { // a song of an album is queued as itself
		p.Source, p.ID, p.Name = "track", "", ""
	} else if (p.Next || p.Last) && x.ref != "" {
		if !s.haQueued(w, r, x, &p) {
			return
		}
	}
	switch p.Source {
	case "favorites", "playlist", "album", "artist", "track", "online", "library_random":
	default:
		writeError(w, http.StatusBadRequest, "bad_source", "这一项不能播放")
		return
	}
	s.playOn(w, r, d, p)
	s.Home.Look(d.DeviceID)
}

// haQueued names the song of a list that is to be queued on its own.
func (s *Server) haQueued(w http.ResponseWriter, r *http.Request, x haRef, p *playRequest) bool {
	if !s.hasLists(w) {
		return false
	}
	ctx, cancel := context.WithTimeout(r.Context(), 15*time.Second)
	defer cancel()
	_, es, ok := s.listOf(ctx, w, cmp.Or(x.value, x.kind))
	if !ok {
		return false
	}
	i := slices.IndexFunc(es, func(e lists.Entry) bool { return e.Ref == x.ref })
	switch {
	case i >= 0 && es[i].Track != nil:
		*p = playRequest{Source: "track", Track: es[i].Track.ID, Next: p.Next, Last: p.Last}
	case i >= 0 && es[i].Key != "":
		s.Lists.Prepare(context.WithoutCancel(r.Context()), es[i:i+1])
		*p = playRequest{Source: "online", ID: es[i].Key, Title: es[i].Title, Artist: es[i].Artist, Next: p.Next, Last: p.Last}
	default:
		writeError(w, http.StatusConflict, "track_moved", "这首已不在播放列表里，刷新后再试")
		return false
	}
	return true
}

func (s *Server) haBusy(w http.ResponseWriter) bool {
	if s.haPushes.take(time.Now()) {
		return false
	}
	writeError(w, http.StatusTooManyRequests, "too_many", "播得太频繁了，每分钟最多 "+strconv.Itoa(pushesMinute)+" 次")
	return true
}

func (s *Server) haPlayURL(w http.ResponseWriter, r *http.Request, raw, title string) {
	title = strings.TrimSpace(title)
	if len([]rune(title)) > 300 {
		title = string([]rune(title)[:300])
	}
	if err := outside.Check(raw); err != nil {
		writeError(w, http.StatusBadRequest, "bad_url", err.Error())
		return
	}
	d, ok := s.target(w, r)
	if !ok || s.haBusy(w) {
		return
	}
	s.pushPlay(w, r, s.haFetcher(r), []store.Device{d}, raw, cmp.Or(title, "Home Assistant"))
	s.Home.Look(d.DeviceID)
}

// haFetcher opens addresses for Home Assistant: what is on the internet, what stands on the
// machine that asks, and the addresses at home an administrator allowed for pushing.
func (s *Server) haFetcher(r *http.Request) *outside.Fetcher {
	near := s.haNear(r)
	ctx := context.WithoutCancel(r.Context())
	on := func() bool { // as it is now: music is fetched for hours
		v, err := s.Store.Setting(ctx, haEnabled)
		return err == nil && v == "1"
	}
	return outside.New(func(hp string) bool {
		c, err := s.pushConfig(ctx)
		return err == nil && on() && slices.Contains(c.Hosts, hp)
	}, func(ip netip.Addr) bool { return slices.Contains(near, ip) && on() })
}

// haNear are the addresses of the machine a request comes from. Home Assistant and Music Assistant
// mostly run on one machine, which can reach its own services anyway. Through a proxy the machine
// is not known, and none is taken for it.
func (s *Server) haNear(r *http.Request) []netip.Addr {
	for _, h := range []string{"Forwarded", "X-Forwarded-For", "X-Real-IP"} {
		if r.Header.Get(h) != "" {
			return nil
		}
	}
	ap, err := netip.ParseAddrPort(r.RemoteAddr)
	if err != nil {
		return nil
	}
	caller := ap.Addr().Unmap().WithZone("")
	out := []netip.Addr{caller}
	// Both on one machine, the caller shows as this container's own network or as this machine
	// itself, while the audio is under the address the machine has at home.
	var here netip.Addr
	if u, err := url.Parse(s.Stream.PreferredHomeBase()); err == nil {
		here, _ = netip.ParseAddr(u.Hostname())
	}
	if !here.IsValid() {
		return out
	}
	addrs, _ := net.InterfaceAddrs()
	return append(out, sameMachine(caller, here.Unmap(), addrs)...)
}

// sameMachine answers with here when caller is on the machine that has that address.
func sameMachine(caller, here netip.Addr, own []net.Addr) []netip.Addr {
	if caller.IsLoopback() || caller == here {
		return []netip.Addr{here}
	}
	inside, mine := false, false
	for _, a := range own {
		p, err := netip.ParsePrefix(a.String())
		if err != nil {
			continue
		}
		p = netip.PrefixFrom(p.Addr().Unmap(), p.Bits())
		mine = mine || p.Addr() == here
		if p.Addr() == caller {
			return []netip.Addr{here}
		}
		inside = inside || p.Contains(caller)
	}
	// The address is not one of ours: we are in a container, and who shares its network is on the
	// same machine. Otherwise the network is the home's, where anybody is.
	if inside && !mine && !slices.ContainsFunc(own, func(a net.Addr) bool {
		p, err := netip.ParsePrefix(a.String())
		return err == nil && p.Contains(here)
	}) {
		return []netip.Addr{here}
	}
	return nil
}

// haSay has a speaker say a text in its own voice; a song of ours goes on afterwards.
func (s *Server) haSay(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Text string `json:"text"`
	}
	if !readJSON(w, r, &req) {
		return
	}
	text := strings.Join(strings.Fields(req.Text), " ")
	if text == "" || len([]rune(text)) > sayMost {
		writeError(w, http.StatusBadRequest, "bad_text", "要念的话在 1 到 "+strconv.Itoa(sayMost)+" 字之间")
		return
	}
	d, ok := s.target(w, r)
	if !ok || s.haBusy(w) {
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
	defer cancel()
	if err := s.Engine.Say(ctx, d.DeviceID, func() string { return text }); err != nil {
		s.Log.Warn("智能家居　没念出来", "音箱", firstNonEmpty(d.Alias, d.Name), "原因", takeover.Describe(err))
		writeError(w, http.StatusBadGateway, "not_done", takeover.Describe(err))
		return
	}
	w.WriteHeader(http.StatusNoContent)
}

// haAnnounce plays a recording over what is on: POST the audio itself, or ?url= an address to
// fetch here (under the same rules for addresses at home as everything else), with ?device= for
// each speaker and ?volume= for this recording only.
func (s *Server) haAnnounce(w http.ResponseWriter, r *http.Request) {
	q := r.URL.Query()
	volume := 0
	if v := q.Get("volume"); v != "" {
		n, err := strconv.Atoi(v)
		if err != nil || n < 0 || n > 100 {
			writeError(w, http.StatusBadRequest, "bad_volume", "音量要在 0 到 100 之间")
			return
		}
		volume = n
	}
	devs, ok := s.speakersOf(w, r, q["device"])
	if !ok || s.haBusy(w) {
		return
	}
	if raw := q.Get("url"); raw != "" {
		ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
		defer cancel()
		b, in, err := s.haFetcher(r).Clip(ctx, raw)
		if err != nil {
			s.pushFailed(w, err)
			return
		}
		s.playOver(ctx, w, r, haOwner, "播报", devs, b, in, clipVolume{set: volume})
		return
	}
	rc := http.NewResponseController(w)
	rc.SetReadDeadline(time.Now().Add(time.Minute))
	rc.SetWriteDeadline(time.Now().Add(90 * time.Second))
	b, err := io.ReadAll(http.MaxBytesReader(w, r.Body, outside.MaxClip))
	if err != nil {
		var big *http.MaxBytesError
		if errors.As(err, &big) {
			writeError(w, http.StatusRequestEntityTooLarge, "too_big", outside.ErrTooBig.Error())
			return
		}
		writeError(w, http.StatusBadRequest, "upload", "音频没传完，再试一次")
		return
	}
	in, err := outside.Inspect(b)
	if err != nil {
		writeError(w, http.StatusUnsupportedMediaType, "not_audio", "这不是能识别的音频")
		return
	}
	s.playOver(r.Context(), w, r, haOwner, "播报", devs, b, in, clipVolume{set: volume})
}

func (s *Server) haJob(w http.ResponseWriter, r *http.Request) {
	s.jobView(w, r.PathValue("id"), haOwner, false, r.Method == http.MethodDelete)
}

// HomeQueue tells the endpoint for home automation what is queued.
func HomeQueue(d *takeover.Dispatcher) func(context.Context, string) (string, *home.Queue) {
	return func(ctx context.Context, id string) (string, *home.Queue) {
		mode, q := d.PlayMode(ctx, id), d.Queue(id)
		if q == nil {
			return mode, nil
		}
		return mode, &home.Queue{Name: q.List, At: q.At, Total: q.Total}
	}
}
