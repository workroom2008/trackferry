"""The library of the service in the media browser of Home Assistant."""
from __future__ import annotations

from collections.abc import Callable
from typing import Any

from homeassistant.components.media_player import BrowseMedia, MediaClass, MediaType

from .const import MEDIA_PREFIX

# class of a row, type of a row, class of what is in it
KINDS = {
    "root": (MediaClass.DIRECTORY, "library", MediaClass.DIRECTORY),
    "folder": (MediaClass.DIRECTORY, "folder", None),
    "playlist": (MediaClass.PLAYLIST, MediaType.PLAYLIST, MediaClass.TRACK),
    "album": (MediaClass.ALBUM, MediaType.ALBUM, MediaClass.TRACK),
    "artist": (MediaClass.ARTIST, MediaType.ARTIST, MediaClass.TRACK),
    "track": (MediaClass.TRACK, MediaType.TRACK, None),
}


def row_class(row: dict[str, Any]) -> MediaClass:
    return KINDS.get(str(row.get("kind")), KINDS["folder"])[0]


def media_row(row: dict[str, Any], picture: Callable[[str, str, str], str], parent: str | None = None) -> BrowseMedia:
    """Turn a row of the service into one of Home Assistant."""
    kind = str(row.get("kind"))
    media_class, media_type, inside = KINDS.get(kind, KINDS["folder"])
    media_id = MEDIA_PREFIX + str(row.get("id") or "")
    title = str(row.get("title") or "")
    # There is no second line: the singer goes behind the title, unless the page is the singer's.
    if (more := row.get("subtitle")) and parent != "artist":
        title = f"{title} - {more}"
    children = row.get("children")
    rows = [media_row(child, picture, kind) for child in children if isinstance(child, dict)] \
        if isinstance(children, list) else None
    if rows and inside is None:
        inside = rows[0].media_class
    cover = row.get("cover")
    return BrowseMedia(
        media_class=media_class, media_content_id=media_id, media_content_type=media_type, title=title,
        can_play=bool(row.get("can_play")), can_expand=bool(row.get("can_open")), children=rows,
        children_media_class=inside, thumbnail=picture(str(media_type), media_id, cover) if cover else None,
        not_shown=max(0, int(row.get("total") or 0) - len(rows)) if rows else 0, can_search=kind == "root",
    )
