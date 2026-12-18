"""Constants of the TrackFerry integration."""
DOMAIN = "trackferry"
CONF_LINKS = "links"
# Speakers the user does not want in Home Assistant.
CONF_EXCLUDED = "excluded"
# Marks what comes from the library of the service; anything else is an address or words.
MEDIA_PREFIX = "trackferry:"
SCHEMA_VERSION = 1
# The service sends a heartbeat every 20 seconds.
SILENCE_SECONDS = 45
RETRY_SECONDS = (1, 2, 5, 10, 30)
