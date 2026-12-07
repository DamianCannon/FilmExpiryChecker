# Film Expiry Checker

Which films on your [Letterboxd](https://letterboxd.com) watchlist can you stream right now, and which are about to leave?

Film Expiry Checker reads your public watchlist, looks each film up on [JustWatch](https://www.justwatch.com), and sorts them:

| Group | Means |
|---|---|
| 🚨 Leaving soon — your services | On a service you have (or a free one), but leaving within your "leaving soon" window |
| ⚠️ Leaving soon — other services | Leaving soon, but only from services you don't have |
| ✅ Available on your services | Yours to watch: on a service you have, or free |
| 📺 Available elsewhere only | Streaming, but only on services you don't have |
| 💷 Rent or buy only | Can only be rented or bought |
| ❌ Not on any streaming service | JustWatch knows it, but nobody streams it |
| ❓ Not found on JustWatch | No match on JustWatch |

Each service shows how it's offered: 📺 subscription, 🆓 free, 💷 rent or buy.

It also suggests what to watch next: **Discover** lists every well-rated film on your services that you haven't seen, best first, and you can browse it from your phone on the sofa.

It runs on your own PC as a desktop app: one click opens it in its own window, pinned to the taskbar.

![The results page: films leaving soon on your services and elsewhere, each with how many days are left and where to watch it, and the status bar saying when the results were updated](docs/screenshot.jpg)

## Is it for you?

It was built for one household. The checking and suggesting work for anyone, and a few parts are tied to that household:

- **You'll need** a Windows 11 PC with the .NET 10 SDK (there's no installer: it builds from this code), a Letterboxd account with a **public watchlist**, and a country [JustWatch](https://www.justwatch.com) covers. No API keys or sign-ups.
- **Works anywhere JustWatch does:** what's on your services, what's leaving, free trials worth taking, history.
- **Discover** leaves out films you've seen, but only knows the ones logged on Letterboxd. If you don't log films, it lists everything, seen or not.
- **In cinemas is North London only**: six cinemas are built in, and the listings come from a London source.
- **It's a personal project, shared as is** under the [MIT licence](LICENSE). Issues and pull requests are welcome, with no promise they'll be taken up.

[Using it yourself](docs/ADAPTING.md) explains the rest: what's fixed in the code, and what would need to change for other people, most worthwhile first.

## Set up (Windows 11)

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). WebView2, which draws the window, is already part of Windows 11.

1. Get the code and build it:
   ```
   git clone https://github.com/DamianCannon/FilmExpiryChecker.git
   cd FilmExpiryChecker
   dotnet build FilmExpiryChecker.slnx -c Release
   ```
2. Make the Start menu and desktop shortcuts:
   ```
   src\FilmExpiryChecker.Launcher\bin\Release\net10.0-windows\FilmExpiryChecker.Launcher.exe --install
   ```
   Run it from the **Release** build: the shortcuts point at whichever launcher made them. Run it again after a fresh clone.
3. Pin it: **Start → right-click Film Expiry Checker → Pin to taskbar**. (Windows 11 only lets you pin things yourself.)
4. Click it. The first time, it opens on **Settings**: enter your Letterboxd username (your watchlist must be public), pick your country, tick the services you have, and save. The first refresh starts straight away.
5. Optional, for Discover and In cinemas: import the films you've seen. In Letterboxd, **Settings → Data → Export your data**, then import the ZIP in this app's Settings. After that, your Letterboxd RSS feed keeps it up to date.

## Using it

- **It refreshes by itself once a day**, the first time you open it each day. **Refresh** in the header does one any time, for instance after adding films to your watchlist. The results you have stay on screen while it refreshes.
- **The status bar** at the bottom says how fresh the results are ("Updated today at 07:12 · 579 films · 20 leaving soon"), or how a refresh is getting on, or why the last one failed.
- **Settings**: change your services or the "leaving soon" window and the results regroup at once, with no refresh. A new username or country needs a refresh, which it offers.
- **History**: every refresh from this week is kept, and the last one of each earlier week (weeks start on Monday); open any of them, download it as CSV, or delete it. Reports from the old command-line version are listed there too.
- **Discover**: every film on your services with enough IMDb votes (set in Settings) that you haven't seen, best first. The score is the mean of the IMDb score and twice the Letterboxd average, or IMDb's alone until Letterboxd's has been read.
  - **Filters**: by service, longest running time, lowest score, short films (SP, under an hour) and features (LP), and only the films you've pinned (📌 Pinned) or that are leaving soon (⏳ Leaving). They're remembered, and shared with the phone.
  - **Click a score to pin the film** to the top; click it again to unpin it.
  - **Not now** hides a film for a week, or until it starts leaving; **Never** hides it for good. Both lists are at the foot of the page, to bring a film back.
  - **The edge colour** says the most pressing thing about a film: red leaving soon, near-black pinned, gold on your watchlist, grey nothing. A watchlist film also says "★ Watchlist".
  - **A film's title** opens it on the service it's on.
  - **Letterboxd ratings** are read a batch at a time: with each refresh, and every hour while the app runs. The count says how far it has got, e.g. "5,845 films (12% ranked)". Ratings are read again once they're old: after 30 days for films from this year or last, after 180 days for older ones.
  - Untick a service in Settings and its films leave Discover at once. Nothing about them is deleted, so ticking it again brings them back as they were.
- **On your phone**:
  1. Tick "Show Discover on phones on my home Wi-Fi" in Settings, and restart the app.
  2. Open the address it gives on your phone, and add it to the Home Screen.

  It's Discover laid out for a phone, with the same filters, pins, Not now and Never, and an Undo. Pins and filters are shared with the PC. Anyone on your Wi-Fi can use it, but nothing else in the app can be reached from it. Your PC's firewall must allow the port on private networks.
- **Trials**: for each service you don't have, what a free trial would let you watch from your watchlist, and the last day to start one so you don't miss what's leaving.
- **In cinemas** (North London only, for now): older films you haven't seen, showing in the next 90 days at the Phoenix, ArtHouse Crouch End, Crouch End Picturehouse, Everyman Muswell Hill, Vue North Finchley and JW3, at times that suit (set in Settings), with IMDb and Letterboxd ratings and booking links. Films seen come from your Letterboxd export (import it in Settings) and your public RSS feed. Listings are from [Clusterflick](https://clusterflick.com), CC BY 4.0.
- On Results, clicking a film's title opens it on Letterboxd in your usual browser.
- **Closing the window stops the app**, unless **Keep running when the window is closed** is ticked in Settings.
  - The app then stays in the notification area. Its icon opens the window again, refreshes now, or quits.
  - Each day it refreshes by itself and reads Discover's ratings bit by bit.
  - It can also start when you sign in to Windows.
  - It only runs while the PC is awake.
- A refresh under way when the app stops keeps what it had done; the next one carries on from there.
- If you change the code, the next click rebuilds the app first. If the new code doesn't build, it says so and opens the last build that worked.

## Where your data lives

Everything is in `%LOCALAPPDATA%\FilmExpiryChecker`, away from the code, so rebuilding or cloning again never touches it:

| | |
|---|---|
| `settings.json` | Your settings |
| `cache\` | What JustWatch said about each film, so a refresh only looks up what's new: kept for 7 days, 2 for films on your services, and never past a leaving date. Also Discover's list of the films on your services (fetched once a day), and what each film's Letterboxd page said |
| `seen-films.json` | The films you've seen, from your Letterboxd export and RSS feed |
| `pinned-films.json`, `not-now-films.json`, `skipped-films.json` | Discover's pins, Not now and Never |
| `runs\` | Each finished refresh, in full |
| `reports\` | CSV and HTML reports from the command line |
| `logs\` | The app's log (`app-<date>.log`), the launcher's (`launcher-<date>.log`), and the app's console output as the launcher saw it (`app-output-<date-time>.log`). Kept for 30 days |
| `WebView2\`, `window.json` | The window's browser profile, and its size and place |

The first time it runs, it copies in the settings, cache and reports from where the old command-line version kept them (it never moves or deletes those).

## The command line

The original command-line version still works, and shares the same data:

```
dotnet run --project src/FilmExpiryChecker.Cli                    # check, and write HTML and CSV reports
dotnet run --project src/FilmExpiryChecker.Cli -- --list-services # list your country's services and their IDs
```

Ctrl+C stops a check part-way, keeping the films done so far.

## Trying things safely

Every part takes `--data <folder>` (or the `FILMEXPIRYCHECKER_DATA` environment variable) to use another data folder, so you can try things without touching your own:

```
FilmExpiryChecker.Launcher.exe -- --data C:\Temp\fec-test --urls http://127.0.0.1:5197
```

Anything after `--` goes to the app; the launcher keeps its own files in that folder too. Without the launcher, `cd src\FilmExpiryChecker.Web` then `dotnet run` opens it in your browser at http://127.0.0.1:5187.

## For developers

```
dotnet build FilmExpiryChecker.slnx -c Release
dotnet test FilmExpiryChecker.slnx
```

| Project | What it is |
|---|---|
| `src/FilmExpiryChecker.Core` | Reading the watchlist, JustWatch, grouping, the data folder, saved runs |
| `src/FilmExpiryChecker.Web` | The Blazor Server app: results, Discover, trials, in cinemas, history, settings, the background refresh, and the phone's plain pages |
| `src/FilmExpiryChecker.Cli` | The command line |
| `src/FilmExpiryChecker.Launcher` | The desktop launcher: starts the app, shows it in a WebView2 window, and stops it on close or keeps it in the notification area |
| `src/FilmExpiryChecker.Launching` | The launcher's decisions, kept apart so they can be tested |
| `tests/FilmExpiryChecker.Tests` | The tests (xUnit and bUnit); none touch the network or your data |
| `tools/make-icon.cs` | Draws the icon: `dotnet run tools/make-icon.cs -- <folder>` |

The work is tracked in [issues](https://github.com/DamianCannon/FilmExpiryChecker/issues).

## A note on the data sources

Neither Letterboxd nor JustWatch offers a public API for this. The app reads your public watchlist pages and films' Letterboxd pages, and asks JustWatch's website the same questions its pages do, pausing between requests. Either site could change in ways that stop it working; when that happens the status bar says so, and your last results stay put. Please use it gently, and for yourself.

Everything the app keeps stays on your PC. It sends nothing about you anywhere, apart from your Letterboxd username in the addresses of your public pages.

## Licence

[MIT](LICENSE). A personal project, shared as is: no warranty, and no promise of support. Cinema listings are from [Clusterflick](https://clusterflick.com), under CC BY 4.0.
