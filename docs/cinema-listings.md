# How each cinema publishes its listings

> **Decided 29 Nov 2026 (the owner's choice):** the cinemas are read from **Clusterflick**
> (clusterflick.com), a free, open-source London cinema aggregator that publishes one JSON file per venue
> (`https://clusterflick.com/datasets/venues/<venue>.json`), refreshed several times a day.
> - **Venue IDs:** `phoenixcinema.co.uk`, `arthousecrouchend.co.uk`, `picturehouses.com-crouch-end`,
>   `everymancinema.com-muswell-hill`, `myvue.com-north-finchley`, and `jw3.org.uk` (added 29 Nov 2026). The list,
>   with each cinema's address, is `ClusterflickListings.Venues`.
> - **Each film:** `title`, `category` (`movie`, `multiple-movies`, `shorts`, `talk`, `tv`), `themoviedb` (`title`,
>   `releaseDate`), `overview` (`directors`, `duration` in ms), and `performances`.
> - **Each performance:** `time` in epoch ms, `bookingUrl`, `screen`, `notes`, and `accessibility`, `occasions`
>   and `status` flags.
> - **Stage streams** (Met Opera, National Theatre Live, Royal Ballet and Opera) are listed as `movie`, so the app
>   marks them by title.
> - **Licence:** the data is CC BY 4.0, so the app credits Clusterflick. It's one person's project, "as is", so a
>   cinema that can't be read is named, and the Phoenix falls back to its own page (below).
> - **Polling:** at most hourly, the dataset page asks; the app keeps listings for a day.
> - **The Phoenix's own page** gives no TMDB ID, so its films are looked up on JustWatch by exact title and year,
>   then on Letterboxd by IMDb ID (#86).
>
> The research behind this choice: the sites themselves, below; and the alternatives, which were commercial APIs
> (International Showtimes from €149 a month, MovieGlu by quote) or a headless browser of our own.

## History: the spike, before Clusterflick was chosen

*Kept as the record of why Clusterflick was chosen. It describes the cinemas' own sites, which the app no longer
reads, except the Phoenix's page as a fallback.*

The spike for **In cinemas** (#55), 29 Nov 2026. A few requests per site, spaced out, after reading each site's
`robots.txt`. Fixtures are in `tests/FilmExpiryChecker.Tests/Fixtures/cinemas/`, trimmed to the structure the app
reads, with synopses, cast and images left out. The ArtHouse fixtures were removed in #86, once nothing read them.

| Cinema | Readable? | Source | Fixture |
|---|---|---|---|
| Phoenix, East Finchley | **Yes** | One public page with the listings as embedded JSON | `phoenix-home.html` |
| ArtHouse Crouch End | **Yes** | Public HTML: the home page for today, and each film's page for all its showings | none now |
| Crouch End Picturehouse | **No, without a browser** | A POST API that needs the page's anti-forgery token | none |
| Everyman Muswell Hill | **No, without a browser** | An encoded `/api/cypher` proxy | none |
| Vue North Finchley | **No, without a browser** | Showtimes fetched by the page's scripts | none |

### Phoenix

- **Request:** `GET https://www.phoenixcinema.co.uk/PhoenixCinemaLondon.dll/Home`. `/whats-on/` redirects here. It's one page of about 760 KB.
- **Where:** an inline script, `var Events = {"Events":[…]}`. Read it as JSON from the opening `{` to its matching `}`.
- **Each event:** `ID`, `Title`, `TypeDescription` (`Film`, `Phoenix Classics`, `Documentaries`, `Opera`, `Theatre`, `Art Live`, `Ballet & Dance`), `Year` (a string), `Director`, `RunningTime` (minutes), `URL` (`…/WhatsOn?f=<ID>`) and `Performances`.
- **Each performance:** `ID`, `StartDate` (`2026-11-30`), `StartTime` (`1930`), `StartTimeAndNotes`, `Notes`, `IsSoldOut` (`Y`/`N`), and flags: `SU` subtitled, `AD` audio described, `CC` closed captions, `QA` with a Q&A, `R` relaxed, `BB` babies. Booking goes through the film's `URL`.
- **Awkward:**
  - The page mixes films with opera, ballet and theatre streams, so keep `Film`, `Phoenix Classics` and `Documentaries`.
  - It covers about six months ahead: 33 events on 29 Nov 2026, the last on 5 Jun 2027.
  - `robots.txt` is an HTML page by mistake, so it sets no rules.
- **Good for "not current releases":** *Phoenix Classics* is exactly that.

### ArtHouse Crouch End

- **Today:** `GET https://www.arthousecrouchend.co.uk/`. The *Today* tab has one `div.performance` per film:
  - `.show-title a` gives the title and `/programme/?programme_id=<id>`;
  - `.show-type` is `Film`, or an event type;
  - `.times a` gives the booking link (`…savoysystems.co.uk/ArthouseCrouchEnd.dll/…TcsPerformance_<id>`), with `.starttime` as `HH:MM` and `.notes` for extras.
- **All showings of a film:** `GET /programme/?programme_id=<id>`. Under *Tickets* come day headings ("Today", "Mon 30 Nov") followed by their times, each with booking links and notes such as `SUBTITLED`. The page also gives `Programme Type`, `Length` (minutes) and `Cert`.
- **A week:** the home page plus about 25 film pages. They're small, but space them out (1 s).
- **Awkward:**
  - **No year:** match by title alone, and confirm by length when there's doubt.
  - **Day headings** have no year, and "Today" depends on the date.
  - **`/programme/` without an ID** says "Sorry no film with that id".
  - **Not usable:** `/calendar/` is built by JavaScript, and the ticketing host's own pages (`ArthouseCrouchEnd.dll/Home`, `/WhatsOn`) hold no listings.
- **`robots.txt`:** only `/wp-admin/` is disallowed.

### Crouch End Picturehouse

- **The listings** come from `POST /api/scheduled-movies-ajax` with `cinema_id=024`. It needs the page's `X-XSRF-TOKEN` and session cookie.
  - Replaying that token from outside a browser was stopped as unauthorised access, and rightly: the token is there to tie requests to a real visit.
  - The cinema page itself has no times or film links without that call.
- **Options:** a real (headless) browser that loads the page as a visitor would and reads what it shows, or leave Picturehouse out.

### Everyman Muswell Hill

- **The page** (`/venues-list/x06sn-everyman-muswell-hill/`) is a Gatsby site run by Webedia. Its `page-data.json` gives the venue ID `X06SN`, but no showtimes.
- **The showtimes** come through `POST /api/cypher`, a proxy whose requests carry an encoded route. Taking that apart would be reverse-engineering something deliberately obscured, so it wasn't attempted.
- **`robots.txt`** disallows `/theaters/`.
- **Options:** a headless browser, or leave Everyman out.

### Vue North Finchley

- **The page** (`/cinema/north-finchley/whats-on`) is Next.js. Its `__NEXT_DATA__` has only CMS content: a film carousel with cast and release dates, and no showtimes.
- **`robots.txt`** disallows `/showing/`, `/screening/` and `/book-tickets/`.
- **Mostly current releases,** so it matters least for "not current releases", apart from occasional re-releases.
- **Options:** a headless browser, or leave Vue out.
