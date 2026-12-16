# The image of the app: one container (OPS-01). Built from the root of the repository (the Compose file does that):
#   docker build .                          the image of JulOS (the last stage, so the default)
#   docker build --target signin .          the image of JulOS.SignIn, the program that serves signing in alone (docs/SIGNIN-SERVICE.md; nothing runs it yet)
# APP_DIR is the folder of the app, BASE_DIR the folder that holds the copy of the base (src/, VERSION; ui/ while a module still embeds it).
# Both programs are built from the one tree under src/ (the shared sign-in code lies in src/JulOS.Core).
ARG APP_DIR=src/JulOS
ARG SIGNIN_DIR=src/JulOS.SignIn
ARG BASE_DIR=base

# The SDK always runs on the platform of the builder, also when the image is built for arm64: the output is plain .NET.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP_DIR
ARG SIGNIN_DIR
ARG BASE_DIR
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY ${BASE_DIR}/VERSION ${BASE_DIR}/VERSION
COPY ${BASE_DIR}/src ${BASE_DIR}/src
COPY src src
# The commit comes from the caller (CI); it only shows in "About". The version stands in Directory.Build.props.
ARG COMMIT=

# one publish stage per program: a build of one image never publishes the other
FROM build AS publish-julos
ARG APP_DIR
ARG COMMIT
RUN dotnet publish ${APP_DIR}/JulOS.csproj -c Release -o /app -p:SourceRevisionId=${COMMIT}

FROM build AS publish-signin
ARG SIGNIN_DIR
ARG COMMIT
RUN dotnet publish ${SIGNIN_DIR}/JulOS.SignIn.csproj -c Release -o /app -p:SourceRevisionId=${COMMIT}

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# BASE_DATA: the folder for the server's own key file; the volume data in the Compose file, so it survives an update (AUTH-04)
ENV ASPNETCORE_HTTP_PORTS=8080 BASE_DATA=/data
# Little memory (0.4, measured on caddy: an idle app around 50-65 MB of its own memory): the workstation collector without a background thread,
# conserve memory, a hard heap ceiling of 192 MB (an app that needs more raises it here, with the reason in its DECISIONS.md), a small first generation,
# no dynamic profile-guided optimisation (it keeps extra code and counters for a CPU gain an admin app does not need).
ENV DOTNET_gcServer=0 DOTNET_gcConcurrent=0 DOTNET_GCConserveMemory=7 DOTNET_GCHeapHardLimit=0xC000000 DOTNET_GCgen0size=0x400000 DOTNET_TieredPGO=0
# What the Compose file does not say lives here (OPS-02): the user, the owner of the data folder, the health check, the start command.
RUN mkdir /data && chown $APP_UID /data
USER $APP_UID
EXPOSE 8080
# healthy means the server answers /api/health with 200, which needs the database too (OPS-04). The runtime image has no curl or wget, so bash asks over
# its /dev/tcp: a few milliseconds of CPU, where starting a whole runtime every 30 seconds costs far more when idle.
HEALTHCHECK --interval=30s --timeout=10s --start-period=40s --retries=3 CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /api/health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && read -r -t 5 _ status _ <&3 && [ \"$status\" = 200 ]"]

# JulOS.SignIn: the same runtime settings (its own data folder, its own database through BASE_DB). Not the default target.
FROM runtime AS signin
COPY --from=publish-signin /app .
ENTRYPOINT ["dotnet", "JulOS.SignIn.dll"]

# JulOS: the last stage, so `docker build .` makes this one.
FROM runtime AS julos
COPY --from=publish-julos /app .
ENTRYPOINT ["dotnet", "JulOS.dll"]
