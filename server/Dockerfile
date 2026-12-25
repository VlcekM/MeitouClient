# Meitou dedicated server (docs/dedicated-server.md): the release's Linux build run headless as `--server --no-gpu --listen 27015`.
# The build context is a folder holding this file, entrypoint.sh and the unpacked linux-x64 release zip as package/ (server-image.yml makes it):
#   docker build -t meitou-server <context>
# No game files are in the image: the Kenshi install is mounted on /kenshi, the saves, settings and caches live in the /data volume.
FROM ubuntu:24.04 AS package
COPY package /opt/meitou
# What only a drawing game uses: NVIDIA's DLSS runtime and NGX client library, AMD's FidelityFX library and the world viewer.
RUN rm -f /opt/meitou/libnvidia-ngx-dlss.so.* /opt/meitou/libmeitou_ngx.so /opt/meitou/libamd_fidelityfx_vk.so /opt/meitou/meitou-viewer*
# The game writes its logs next to its executable (GameLog.Open): links put them in the data volume's logs folder (entrypoint.sh makes it).
RUN for log in log.txt log_actions.txt log_dialogue.txt; do ln -s /data/logs/$log /opt/meitou/$log; done
COPY entrypoint.sh /opt/meitou/server-entrypoint.sh
RUN chmod 755 /opt/meitou/server-entrypoint.sh

FROM ubuntu:24.04
# ICU for .NET's globalization; certificates for HTTPS (the Steam Workshop and mod downloads).
RUN apt-get update \
    && apt-get install -y --no-install-recommends libicu74 ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY --from=package /opt/meitou /opt/meitou
# The data volume belongs to the user the server runs as (ubuntu, uid 1000); a host folder mounted there must be writable by that uid.
RUN mkdir -p /data /kenshi && chown ubuntu:ubuntu /data
# The shared client disables tiering and limits Server GC to 4 heaps to avoid desktop frame stalls.
# Let long-running multi-core servers specialize hot code and spread GC work across 8 unpinned heaps. GCHighMemPercent is hexadecimal (97):
# at the default 90 % of the memory limit every full collection stops the world for about a second. GCgen0MaxBudget is 32 MB a heap, hexadecimal,
# twice the client's (docs/engine.md "GC").
ENV KENSHI_PATH=/kenshi \
    MEITOU_DATA_DIR=/data \
    DOTNET_TieredCompilation=1 \
    DOTNET_TieredPGO=1 \
    DOTNET_GCgen0MaxBudget=0x2000000 \
    DOTNET_GCHeapCount=8 \
    DOTNET_GCNoAffinitize=1 \
    DOTNET_GCHighMemPercent=0x61
VOLUME /data
WORKDIR /data
USER ubuntu
EXPOSE 27015/udp
ENTRYPOINT ["/opt/meitou/server-entrypoint.sh"]
