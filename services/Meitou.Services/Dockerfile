# Meitou services, published Native AOT: one static executable on the chiseled runtime-deps image (no .NET runtime, no shell).
# Built from the repository root (it needs Directory.Build.props):
#   docker build -f services/Meitou.Services/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY Directory.Build.props Directory.Build.targets ./
COPY services/Meitou.Services/Meitou.Services.csproj services/Meitou.Services/
RUN dotnet restore services/Meitou.Services/Meitou.Services.csproj -r linux-x64
COPY services/Meitou.Services/ services/Meitou.Services/
# The server list's question and answer, shared with the game (linked in the project file).
COPY src/Meitou.Core/Online/ReportText.cs src/Meitou.Core/Online/Server*.cs src/Meitou.Core/Online/
RUN dotnet publish services/Meitou.Services/Meitou.Services.csproj -c Release -r linux-x64 -o /out --no-restore
# The feedback attachments' folder, owned by the app user: a volume mounted on /data starts as a copy of it.
RUN mkdir -p /data/feedback

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute-chiseled
WORKDIR /app
COPY --from=build /out/meitou-services .
COPY --from=build --chown=$APP_UID /data /data
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["./meitou-services"]
