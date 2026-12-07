# Using it yourself, and what would need to change

Film Expiry Checker was built for one household: one Letterboxd account, UK streaming services, a Windows 11 PC and the cinemas of North London. Much of it already works for anyone. Some of it only makes sense for that household. This page says which is which, and lists the changes that would make it useful to more people, most worthwhile first.

It's a personal project, shared as is under the [MIT licence](../LICENSE). Nobody is working on this list. Issues and pull requests are welcome, with no promise they'll be taken up.

## What you need

| | |
|---|---|
| **A Windows 11 PC** | For the desktop window, the taskbar pin, the notification-area icon and starting at sign-in. Without one, see [Not on Windows](#not-on-windows). |
| **The .NET 10 SDK** | Not just the runtime. The launcher builds the app from the code, and builds it again when the code changes. There's no installer or ready-made download. |
| **A Letterboxd account with a public watchlist** | The watchlist is the list of films checked. A private or empty one stops a refresh, and Settings says why. |
| **A country JustWatch covers** | 34 are offered by name in Settings. Any other two-letter country code can be typed in. The services listed are that country's. |
| **No API keys** | Nothing needs signing up for. |

## What works for whom

| Part | Works for anyone? | Notes |
|---|---|---|
| **Results** (watchlist films by where you can stream them, and what's leaving) | ✅ Yes | Your country and services come from Settings. Whether a film is a subscription, free or rent-or-buy comes from JustWatch, so no service is hard-coded. |
| **Trials** | ✅ Yes | Built from the same results. |
| **History** and CSV downloads | ✅ Yes | |
| **Discover** (well-rated films on your services you haven't seen) | ⚠️ Only if you log films on Letterboxd | See [Films you've seen](#films-youve-seen). |
| **The phone view** | ⚠️ On a home network you trust | No sign-in, plain HTTP. Anyone on the same Wi-Fi can use it, and needs only the address. It can only reach Discover. You set up the firewall yourself. |
| **In cinemas** | ❌ North London only | Six cinemas are built in, and the listings come from [Clusterflick](https://clusterflick.com), which covers London only. Elsewhere the page shows those six cinemas' films, which are no use to you. |
| **The family calendar** (on In cinemas) | ⚠️ Google Calendar assumed | Any iCal address should be read. The wording, the hint and the "+ calendar" links are Google's. |
| **The command line** | ✅ Yes | Older, and still works. Reads the same data folder. |

### Films you've seen

Discover and In cinemas leave out films you've seen. They only know about a film if it's logged on Letterboxd:

- **The export**: in Letterboxd, Settings → Data → Export your data, then import the ZIP in this app's Settings. That brings in every film you've marked as watched.
- **The RSS feed**: read on each refresh. It only holds your recent diary entries, so it keeps things up to date after one import but can't replace it.

**If you don't log films**, nothing is left out. Discover lists every well-rated film on your services, including ones you've seen, and the only way to hide one is **Never**, one film at a time. Results and Trials don't use films seen at all.

### Where your data goes

Everything is kept on your PC, in `%LOCALAPPDATA%\FilmExpiryChecker`. The app reads public pages only: your watchlist, RSS feed and films' pages on Letterboxd; JustWatch's catalogue; Clusterflick's listings; the Phoenix cinema's own page if Clusterflick can't be reached; and your calendar's secret iCal address, if you give it one. It sends nothing about you anywhere, except your Letterboxd username in those page addresses.

Neither Letterboxd nor JustWatch offers a public API for this. The app reads their pages, and asks JustWatch's website the questions its own pages ask, pausing between requests. Either could change and stop it working, or object to it. Use it gently and for yourself.

### Not on Windows

Only the launcher is Windows-only: the window, pin, notification-area icon and start at sign-in. The app itself is ordinary .NET 10, and should run anywhere .NET does. It hasn't been tried:

```
cd src/FilmExpiryChecker.Web
dotnet run
```

Then open http://127.0.0.1:5187 in a browser. The daily refresh only happens while it's running.

## What's fixed in the code

These are the places an adapter would start from.

| What | Where | Effect |
|---|---|---|
| The six cinemas, with their addresses | `Core/Cinemas/ClusterflickListings.cs` (`Venues`) | In cinemas always reads these. No setting changes or turns them off. |
| London time for cinema listings and all-day calendar events | `Core/Cinemas/Screening.cs` (`LondonTime`) | Right for London only. Everything else uses the PC's own time zone. |
| The Phoenix cinema's own page, as a fallback | `Core/Cinemas/PhoenixListings.cs` | Only for that one cinema. |
| English titles and `en-GB` requests to JustWatch | `Core/JustWatch/JustWatchClient.cs` | Titles are in English whatever your country, which may not match how a service names a film. |
| Google Calendar links ("+ calendar") | `Core/Cinemas/CalendarLink.cs` | Other calendars get Google's page. |
| The taskbar identity `DamianCannon.FilmExpiryChecker` | `Launcher/NativeMethods.cs`, `Launcher/Shortcuts.cs` | Fine as it is. A fork installed beside the original should change it, or the two share one taskbar icon. Changing it breaks an existing pin. |
| Ports: 5187 for the app, 5081 for the phone | `Web/appsettings.json`, `Launcher/Launch.cs`, Settings | Change them if something else uses them. |
| Defaults that suit a UK household | `Core/Config/AppSettings.cs` | Country GB, cinema from 19:00 on weekdays, 30 minutes' travel. All can be changed in Settings. |
| British English throughout the pages | everywhere | |

## What would need to change, in order

Ordered by value for the effort: what makes it work for the most people first. Effort is rough: **S** is an evening, **M** a few, **L** a project.

1. **Let a fresh clone run as intended.** S. *Done*: the web app's `appsettings.json` wasn't committed, so a clone started without its list of allowed host names. Still worth adding: a `global.json` pinning the SDK, and a check on a clean machine that the steps in the README work start to finish.
2. **Make In cinemas optional, and off unless set up.** S. Today it runs for everyone and shows North London's films. Turned off, the page and its menu entry go, and nothing is read from Clusterflick. This removes the most confusing part for anyone outside London at the least cost.
3. **Ask JustWatch for titles in your country's language.** S. Take the language from the country picked in Settings, not a fixed `en` and `en-GB`, keeping English as the fallback.
4. **Say "calendar", not "Google Calendar" and "family calendar".** S to M. Any iCal address already works. Offer an `.ics` file for "+ calendar" as well as the Google link, and word Settings for any provider.
5. **A way to mark films seen without Letterboxd.** M. For people who don't log films, Discover is a list of everything. Options, simplest first: a **Seen it** button on Discover and the phone (which `Never` nearly is already), or importing an IMDb ratings CSV or a Trakt export into the same seen-films list.
6. **Choose your cinemas in Settings, from Clusterflick's list.** M. Clusterflick publishes every London venue it covers. Let Settings pick from them, so any Londoner gets their own cinemas, not these six. Needs the `Venues` list moved into settings, and the Phoenix fallback kept only for the Phoenix.
7. **A download that doesn't need the SDK.** M to L. A published, self-contained build (or an installer) for people who won't build code. The launcher's rebuild-on-change would be switched off in that build. This is what most non-developers would need before they'd try it at all.
8. **A PIN for the phone view.** M. Fine on a home network. On a shared one, such as a flat, a student house or a café, anyone could pin or hide films. A short PIN, asked once per phone and remembered, would be enough.
9. **Cinemas outside London.** L. Clusterflick is London's. Other places need their own source, behind the same `ICinemaListings` interface the cinemas use now, and each cinema's own time zone in place of `LondonTime`. Worth it only city by city, as people ask.
10. **Other platforms for the desktop window.** L. The window is WebView2 and Windows Forms. Running in a browser (see [Not on Windows](#not-on-windows)) or installing the page as an app from the browser covers most of the need, so a native window for macOS or Linux is low on the list.

Not on the list, on purpose:

- **More than one person per copy.** Each data folder is one person's: one watchlist, one set of services. Two people can each have their own with `--data`. Accounts and sign-in would be a different app.
- **Official APIs.** There aren't any for this from Letterboxd or JustWatch. If they appear, they'd replace the page reading, which is the part most likely to break.
