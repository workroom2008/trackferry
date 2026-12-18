"""Have a speaker say something in its own voice."""
from __future__ import annotations

from homeassistant.components.notify import NotifyEntity
from homeassistant.core import HomeAssistant
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from . import TrackFerryEntry
from .entity import SpeakerEntity, add_speakers

PARALLEL_UPDATES = 0


async def async_setup_entry(hass: HomeAssistant, entry: TrackFerryEntry,
                            async_add_entities: AddConfigEntryEntitiesCallback) -> None:
    hub = entry.runtime_data
    entry.async_on_unload(add_speakers(hub, async_add_entities, lambda key: SayNotify(hub, key)))


class SayNotify(SpeakerEntity, NotifyEntity):
    _attr_translation_key = "say"
    _attr_icon = "mdi:bullhorn-variant"

    def __init__(self, hub, speaker_id: str) -> None:
        super().__init__(hub, speaker_id)
        self._attr_unique_id = f"{speaker_id}_say"

    @property
    def available(self) -> bool:
        return super().available and self.can("say")

    async def async_send_message(self, message: str, title: str | None = None) -> None:
        text = f"{title}，{message}" if title else message
        await self.ask(self.hub.client.say(self.speaker_id, text))
