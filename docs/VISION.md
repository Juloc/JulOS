# Vision: one family system

The big plan of the whole app family, kept here because JulOS is where it comes together (the owner, 13 Dec 2026). What JulOS builds right now is in [SCOPE.md](SCOPE.md); the older vision of a remote-first JulOS is in git history.

1. **One family system on our own server.** JulOS is a real desktop in the browser, like Windows 11 or macOS: apps open as windows, side by side. On the phone it is a home screen like the Pixel launcher.
2. **One sign-in.** JulOS is the sign-in centre of every app. The family sees their own apps; the owner also sees the admin apps: Remote (PCs, their management and updates), Docker, Caddy and the AI for the servers.
3. **Secure without nagging.** No repeated passkey prompts. For a risky step the button is the confirmation, backed by roles and by a clear display of what will happen.
4. **base is the shared frame, and the app chats extend it.** Sign-in, look, shell, store and every shared part live in base, and what is in base stays there. Nothing is ever built twice: before building a part, look whether base or another app has it. When a shared part is missing, the app's chat builds it directly in base, on its own branch from base's dev, with base's tests; the base chief checks and merges it the same day, and the app uses it through a base dev tag. No copies in an app (owner, 13 Dec).
5. **Apps arrive with one click.** The JulOS store installs them through docker-app; their images are built publicly on GitHub.
6. **Everything can be found, by people and by the AI, with the same rights.** The AI asks for approval through JulOS. A person sees only the people of their own group.
7. **Focus.** JulOS, Remote, To-Do with Calendar, Finance, School Notes, Caddy and Pages, plus docker-app, AI and Files. Parked: Jularr, drift, Cleaner and the idea folders.
8. **How we work.** Finish before widening. Progress means live and used by the owner. Releases come in waves.
