"""Play state of each speaker, as TrackFerry knows it, and everything that can be played on it."""
from __future__ import annotations

from datetime import datetime
import logging
from typing import Any

import aiohttp

from homeassistant.components import media_source
from homeassistant.components.media_player import (
    BrowseError, BrowseMedia, MediaPlayerDeviceClass, MediaPlayerEnqueue, MediaPlayerEntity,
    MediaPlayerEntityFeature as Feature, MediaPlayerState, MediaType, RepeatMode, SearchMedia, SearchMediaQuery,
    async_process_play_media_url,
)
from homeassistant.const import MATCH_ALL
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback
from homeassistant.helpers.network import is_hass_url

from . import TrackFerryEntry
from .browse import media_row, row_class
from .client import AUDIO_LIMIT, TrackFerryError
from .const import MEDIA_PREFIX
from .entity import SpeakerEntity, add_speakers

_LOGGER = logging.getLogger(__name__)
PARALLEL_UPDATES = 0
STATES = {"playing": MediaPlayerState.PLAYING, "paused": MediaPlayerState.PAUSED,
          "idle": MediaPlayerState.IDLE, "off": MediaPlayerState.OFF}
FEATURES = {
    "play": Feature.PLAY, "pause": Feature.PAUSE, "stop": Feature.STOP,
    "volume": Feature.VOLUME_SET | Feature.VOLUME_STEP | Feature.VOLUME_MUTE,
    "next": Feature.NEXT_TRACK, "previous": Feature.PREVIOUS_TRACK, "seek": Feature.SEEK,
    "mode": Feature.SHUFFLE_SET | Feature.REPEAT_SET,
    "media": Feature.PLAY_MEDIA | Feature.BROWSE_MEDIA | Feature.SEARCH_MEDIA | Feature.MEDIA_ENQUEUE,
    "announce": Feature.MEDIA_ANNOUNCE,
}
EXTRA = ("activity", "source_kind", "play_id", "track_id", "playback_rate", "cover_colors", "last_request", "stale", "play_mode",
         "queue")
# Words for what a name is, so that it is not taken for a song.
ASKING = {MediaType.PLAYLIST: "播放歌单{}", MediaType.ALBUM: "播放专辑{}", MediaType.ARTIST: "播放{}的歌"}
# Sources of Home Assistant without any sound.
PICTURES = {"ai_task", "camera", "image", "image_upload"}
AUDIO_TIMEOUT = aiohttp.ClientTimeout(total=40)


async def async_setup_entry(hass: HomeAssistant, entry: TrackFerryEntry,
                            async_add_entities: AddConfigEntryEntitiesCallback) -> None:
    hub = entry.runtime_data
    entry.async_on_unload(add_speakers(hub, async_add_entities, lambda key: SpeakerPlayer(hub, key)))


def seconds(value: Any) -> float | None:
    return value / 1000 if isinstance(value, (int, float)) and value >= 0 else None


def is_address(media_id: str) -> bool:
    return media_id.startswith(("http://", "https://", "/"))


class SpeakerPlayer(SpeakerEntity, MediaPlayerEntity):
    _attr_translation_key = "player"
    _attr_device_class = MediaPlayerDeviceClass.SPEAKER
    _attr_media_content_type = MediaType.MUSIC
    _attr_media_image_remotely_accessible = False
    _attr_volume_step = 0.05
    # Only the play state itself goes to the database: spoken requests, songs and positions do not.
    _unrecorded_attributes = frozenset({MATCH_ALL})

    def __init__(self, hub, speaker_id: str) -> None:
        super().__init__(hub, speaker_id)
        self._attr_unique_id = f"{speaker_id}_player"
        self._loud: float | None = None  # the volume before it was muted from here
        # The address played last from here, with what the caller said about it. It tells Music
        # Assistant that its own stream is on.
        self._link: dict[str, Any] = {}

    @property
    def link(self) -> dict[str, Any]:
        """What is known of the address that is on now; nothing once something else is."""
        play = self.speaker.get("play_id")
        return self._link if play is not None and self._link.get("play_id") == play else {}

    @property
    def supported_features(self) -> Feature:
        result = Feature(0)
        for action, feature in FEATURES.items():
            if self.can(action):
                result |= feature
        return result

    @property
    def state(self) -> MediaPlayerState | None:
        state = STATES.get(self.speaker.get("state"))
        if state is MediaPlayerState.IDLE and self.speaker.get("activity") == "starting":
            return MediaPlayerState.BUFFERING
        return state

    @property
    def volume_level(self) -> float | None:
        volume = self.speaker.get("volume")
        return volume / 100 if isinstance(volume, (int, float)) else None

    @property
    def is_volume_muted(self) -> bool | None:
        return self.speaker.get("muted")

    @property
    def shuffle(self) -> bool | None:
        mode = self.speaker.get("play_mode")
        return mode == "shuffle" if mode else None

    @property
    def repeat(self) -> RepeatMode | None:
        mode = self.speaker.get("play_mode")
        if not mode:
            return None
        return {"one": RepeatMode.ONE, "order": RepeatMode.OFF}.get(mode, RepeatMode.ALL)

    @property
    def media_content_id(self) -> str | None:
        if url := self.link.get("url"):
            return url
        track = self.speaker.get("track_id")
        return f"{MEDIA_PREFIX}track?track={track}" if track else None

    @property
    def media_title(self) -> str | None:
        return self.link.get("title") or self.speaker.get("title")

    @property
    def media_artist(self) -> str | None:
        return self.link.get("artist") or self.speaker.get("artist")

    @property
    def media_album_name(self) -> str | None:
        return self.link.get("album") or self.speaker.get("album")

    @property
    def media_playlist(self) -> str | None:
        return (self.speaker.get("queue") or {}).get("name") or None

    @property
    def media_duration(self) -> float | None:
        return seconds(self.speaker.get("duration_ms")) or self.link.get("duration")

    @property
    def media_position(self) -> float | None:
        return seconds(self.speaker.get("position_ms"))

    @property
    def media_position_updated_at(self) -> datetime | None:
        return self.hub.local_time(self.speaker.get("position_updated_at"))

    @property
    def source(self) -> str | None:
        return self.speaker.get("source")

    @property
    def media_image_hash(self) -> str | None:
        if image := self.link.get("image"):
            return f"{hash(image) & 0xffffffffffffffff:x}"
        return self.speaker.get("cover_version") if self.speaker.get("cover") else None

    async def async_get_media_image(self) -> tuple[bytes | None, str | None]:
        if image := self.link.get("image"):
            return await self._async_fetch_image_from_cache(image)
        return await self._cover(self.speaker.get("cover"))

    async def _cover(self, path: Any, size: int = 600) -> tuple[bytes | None, str | None]:
        if not isinstance(path, str):
            return None, None
        try:
            return await self.hub.client.cover(path, size)
        except TrackFerryError as err:
            _LOGGER.debug("Cover not available: %s", err)
            return None, None

    @property
    def extra_state_attributes(self) -> dict[str, Any]:
        return {"trackferry_id": self.speaker_id, "has_lyrics": bool(self.speaker.get("lyrics")),
                "linked_entity": self.hub.linked_entity(self.speaker_id),
                **{key: self.speaker.get(key) for key in EXTRA}}

    async def async_media_play(self) -> None:
        await self.control("play")

    async def async_media_pause(self) -> None:
        await self.control("pause")

    async def async_media_stop(self) -> None:
        await self.control("stop")

    async def async_media_next_track(self) -> None:
        await self.control("next")

    async def async_media_previous_track(self) -> None:
        await self.control("previous")

    async def async_media_seek(self, position: float) -> None:
        values = {"position": max(0, round(position * 1000))}
        if play := self.speaker.get("play_id"):
            values["run_id"] = play  # not in the song that has followed meanwhile
        await self.control("seek", **values)

    async def async_set_shuffle(self, shuffle: bool) -> None:
        await self.control("mode", mode="shuffle" if shuffle else "loop")

    async def async_set_repeat(self, repeat: RepeatMode) -> None:
        if repeat == RepeatMode.ALL and self.shuffle:
            return  # a shuffled list starts over by itself
        await self.control("mode", mode={RepeatMode.ONE: "one", RepeatMode.OFF: "order"}.get(repeat, "loop"))

    async def async_set_volume_level(self, volume: float) -> None:
        await self.control("volume", volume=max(0, min(100, round(volume * 100))))

    async def async_mute_volume(self, mute: bool) -> None:
        if mute:
            if self.volume_level:
                self._loud = self.volume_level
            await self.async_set_volume_level(0)
        elif not self.volume_level:
            await self.async_set_volume_level(self._loud or 0.2)

    # Looking through the library

    def _picture(self, media_type: str, media_id: str, cover: str) -> str:
        return self.get_browse_image_url(media_type, media_id, media_image_id=cover)

    async def async_get_browse_image(self, media_content_type: str, media_content_id: str,
                                     media_image_id: str | None = None) -> tuple[bytes | None, str | None]:
        return await self._cover(media_image_id, 160)

    async def async_browse_media(self, media_content_type: MediaType | str | None = None,
                                 media_content_id: str | None = None) -> BrowseMedia:
        def audio(item: BrowseMedia) -> bool:
            return item.media_content_type.startswith("audio/")

        if media_content_id and media_source.is_media_source_id(media_content_id):
            return await media_source.async_browse_media(self.hass, media_content_id, content_filter=audio)
        try:
            page = await self.hub.client.browse((media_content_id or "").removeprefix(MEDIA_PREFIX))
        except TrackFerryError as err:
            raise BrowseError(f"TrackFerry 打不开这一项：{err}") from err
        result = media_row(page, self._picture)
        if page.get("kind") == "root":
            try:
                more = await media_source.async_browse_media(self.hass, None, content_filter=audio)
            except BrowseError:
                return result
            # One source alone is shown as itself.
            sources = [more] if more.domain else more.children or []
            result.children = [*(result.children or []),
                               *(row for row in sources if getattr(row, "domain", None) not in PICTURES)]
        return result

    async def async_search_media(self, query: SearchMediaQuery) -> SearchMedia:
        try:
            rows = await self.hub.client.search(query.search_query)
        except TrackFerryError as err:
            raise HomeAssistantError(f"TrackFerry 搜索失败：{err}") from err
        if query.media_filter_classes:
            rows = [row for row in rows if row_class(row) in query.media_filter_classes]
        return SearchMedia(result=[media_row(row, self._picture) for row in rows])

    # Playing

    async def async_play_media(self, media_type: MediaType | str, media_id: str,
                               enqueue: MediaPlayerEnqueue | None = None, announce: bool | None = None,
                               **kwargs: Any) -> None:
        extra = kwargs.get("extra") or {}
        if media_source.is_media_source_id(media_id):
            media_id = (await media_source.async_resolve_media(self.hass, media_id, self.entity_id)).url
        address = is_address(media_id)
        if announce:
            await self._announce(media_id, extra.get("volume"))
            return
        order = {"next": True} if enqueue is MediaPlayerEnqueue.NEXT else \
            {"last": True} if enqueue is MediaPlayerEnqueue.ADD else {}
        if address:
            if order:
                raise HomeAssistantError("网址不能排队，只能马上播放")
            await self._play_address(async_process_play_media_url(self.hass, media_id), extra)
            return
        if media_id.startswith(MEDIA_PREFIX):
            what: dict[str, Any] = {"id": media_id.removeprefix(MEDIA_PREFIX)}
        elif order:
            rows = await self.ask(self.hub.client.search(media_id))
            first = next((row for row in rows if row.get("kind") == "track"), None)
            if first is None:
                raise HomeAssistantError(f"没有找到“{media_id}”")
            what = {"id": first["id"]}
        else:
            what = {"text": ASKING.get(media_type, "{}").format(media_id)}
        await self.ask(self.hub.client.play(self.speaker_id, **what, **order))

    async def _play_address(self, url: str, extra: dict[str, Any]) -> None:
        about = extra.get("metadata") if isinstance(extra.get("metadata"), dict) else {}

        def word(*keys: str) -> str | None:
            return next((about[key] for key in keys if isinstance(about.get(key), str) and about[key]), None)

        title = word("title") or (extra.get("title") if isinstance(extra.get("title"), str) else None)
        image = word("imageUrl") or (extra.get("thumb") if isinstance(extra.get("thumb"), str) else None)
        answer = await self.ask(self.hub.client.play(self.speaker_id, url=url, title=title or ""))
        runs = [row.get("run_id") for row in answer.get("targets") or [] if isinstance(row, dict)]
        length = about.get("duration")
        self._link = {
            "play_id": runs[0] if runs else None, "url": url, "title": title,
            "artist": word("artist"), "album": word("albumName", "album"),
            "image": image if image and image.startswith(("http://", "https://")) else None,
            "duration": length if isinstance(length, (int, float)) and length > 0 else None,
        }
        self.async_write_ha_state()

    async def _announce(self, media_id: str, volume: Any) -> None:
        if media_id.startswith(MEDIA_PREFIX):
            raise HomeAssistantError("曲库里的歌不能当播报放，去掉 announce 再试")
        if not is_address(media_id):
            await self.ask(self.hub.client.say(self.speaker_id, media_id))
            return
        url = async_process_play_media_url(self.hass, media_id)
        level = max(0, min(100, int(volume))) if isinstance(volume, (int, float)) else None
        if is_hass_url(self.hass, url):
            # Its own (TTS, media sources): Home Assistant reads it, so its address need not be
            # reachable for the service.
            sound = await self._download(url)
            await self.ask(self.hub.client.announce(self.speaker_id, sound, level))
            return
        # Anything else TrackFerry fetches, under its own rules: Home Assistant fetching it would
        # let any address its machine can reach in, past the list of allowed ones at home.
        await self.ask(self.hub.client.announce(self.speaker_id, volume=level, url=url))

    async def _download(self, url: str) -> bytes:
        # Its own certificate may be for another name. Only its own address comes here; a redirect
        # could lead anywhere, so none is followed.
        session = async_get_clientsession(self.hass, verify_ssl=False)
        try:
            async with session.get(url, timeout=AUDIO_TIMEOUT, allow_redirects=False) as response:
                if response.status != 200:
                    raise HomeAssistantError(f"播报的音频取不到：HTTP {response.status}")
                sound = bytearray()
                async for chunk in response.content.iter_chunked(65536):
                    sound += chunk
                    if len(sound) > AUDIO_LIMIT:
                        raise HomeAssistantError("播报的音频太大，最多 8 MB")
        except (aiohttp.ClientError, TimeoutError) as err:
            raise HomeAssistantError(f"播报的音频取不到：{type(err).__name__}") from err
        return bytes(sound)
