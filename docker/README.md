# Tasia Jellyfin Extensions - Docker Installation

## Docker Compose Example

Add the plugin ZIPs to your Jellyfin container's plugin directory:

```yaml
services:
  jellyfin:
    image: jellyfin/jellyfin:10.10.7
    container_name: jellyfin
    volumes:
      - ./config:/config
      - ./media:/media
      - ./plugins/Tasia.WebDav.1.0.0.zip:/tmp/Tasia.WebDav.1.0.0.zip
      - ./plugins/Tasia.YouTube.1.0.0.zip:/tmp/Tasia.YouTube.1.0.0.zip
    network_mode: host
    restart: unless-stopped
```

Then, in the container, extract the plugins:

```bash
docker exec -it jellyfin bash
unzip /tmp/Tasia.WebDav.1.0.0.zip -d /config/plugins/TasiaWebDav/
unzip /tmp/Tasia.YouTube.1.0.0.zip -d /config/plugins/TasiaYouTube/
exit
docker restart jellyfin
```

## Dockerfile Example

```dockerfile
FROM jellyfin/jellyfin:10.10.7

COPY Tasia.WebDav.1.0.0.zip /tmp/
COPY Tasia.YouTube.1.0.0.zip /tmp/

RUN unzip /tmp/Tasia.WebDav.1.0.0.zip -d /config/plugins/TasiaWebDav/ && \
    unzip /tmp/Tasia.YouTube.1.0.0.zip -d /config/plugins/TasiaYouTube/ && \
    rm /tmp/Tasia.WebDav.1.0.0.zip /tmp/Tasia.YouTube.1.0.0.zip
```
