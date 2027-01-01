<p align="center"><img src="docs/pictures/head.webp" alt="JulOS: your own desk in the browser, all your apps and one sign-in"></p>

<p align="center">
  <a href="https://github.com/Juloc/JulOS/releases"><img src="https://img.shields.io/github/v/release/Juloc/JulOS?include_prereleases&display_name=release&label=release&color=6d57c8" alt="Newest release"></a>
  <img src="https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/PostgreSQL-18-4169e1?logo=postgresql&logoColor=white" alt="PostgreSQL 18">
  <img src="https://img.shields.io/badge/Docker-ready-2496ed?logo=docker&logoColor=white" alt="Runs in Docker">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-MIT-2ea44f" alt="MIT licence"></a>
</p>

<p align="center">
  <a href="#install-it">Install</a> ·
  <a href="https://github.com/Juloc/JulOS/releases">What is new</a> ·
  <a href="https://github.com/Juloc/JulOS/issues">Something is wrong?</a>
</p>

## A desk, not a list of links

Your apps open in windows, side by side, with a taskbar and a start menu. Close the lid, come back later, and everything is where you left it.

![The JulOS desk with three windows side by side](docs/pictures/desk.webp)

## Sign in once

One password and one code, or your fingerprint. Every app knows you after that, and you decide who in the house may use what.

<img src="docs/pictures/home-phone.webp" width="49%" alt="The home screen on a phone"> <img src="docs/pictures/home-phone-dark.webp" width="49%" alt="The home screen on a phone in the dark">

## New apps with one press

Pick one in the store, press Install, done. Updates come the same way.

![The store with apps ready to install](docs/pictures/store.webp)

<p align="center"><img src="docs/pictures/apps.webp" width="640" alt="The icons of the apps"></p>

## Your computers, all in one place

See which one is on, and open its screen or a terminal with [Remote](https://github.com/Juloc/remote).

![The list of computers, three of them on](docs/pictures/machines.webp)

## An AI that asks first

It can help in all your apps. Unless you tell it otherwise, you get a question on your phone before it changes anything.

<p align="center"><img src="docs/pictures/approval-phone.webp" width="49%" alt="The AI asks on a phone before it adds an appointment"></p>

## Install it

All you need is Docker and one file:

```bash
curl -O https://raw.githubusercontent.com/Juloc/JulOS/main/docker-compose.yml
docker compose up -d
docker compose logs app
```

Open `http://localhost:8080` and type in the setup code from the last command.

To update, run `docker compose pull` and then `docker compose up -d` again.

A reverse proxy, your computers and the backup: [docs/INSTALL.md](docs/INSTALL.md).
