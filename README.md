# DOT Notifications

A Discord bot and web dashboard that posts mountain pass and road updates from state departments of transportation. New states, commands and features are added as C# plugins.

Washington (WSDOT), Idaho (ITD) and Oregon (ODOT) are included. Each plugin reports mountain passes and road alerts. WSDOT and the public Idaho and Oregon feeds need no key.

- **In Discord:** each change is posted as a new message, and the previous message about that pass is marked as superseded with a link to the new one. A role can be pinged.
- **On the dashboard:** sign in with Discord, add the bot to your servers, choose what is posted where, and turn commands or plugins on and off per server.
- **For the bot owner:** upload, start, configure and remove plugins without a restart.

> Conditions come from the DOT and can be late or wrong. Always check with the DOT before you travel.

## Set up

You need Docker and a Discord application.

1. Create an application at <https://discord.com/developers/applications>.
   - **Bot** page: reset the token and copy it. No privileged intents are needed.
   - **OAuth2** page: copy the client ID and secret, and add the redirect `http://localhost:8080/signin-discord` (or your own address followed by `/signin-discord`).
2. Copy `.env.example` to `.env` and fill it in.
3. Run `docker compose up -d --build`.
4. Open <http://localhost:8080>, sign in, choose **Add bot** next to a server, then **Manage** to add a notification. **Send test** checks that the bot can post.

The first check of each source only records the current state. Messages start with the next change.

### Settings

| Variable | Meaning |
|---|---|
| `DISCORD_TOKEN`, `DISCORD_CLIENT_ID`, `DISCORD_CLIENT_SECRET` | From the Discord application |
| `OWNER_IDS` | Discord user IDs that may open the Plugins page, comma separated |
| `PLUGIN_UPLOAD_PASSWORD` | Asked for before plugin code is uploaded, started, turned off or removed. Empty turns these off |
| `PUBLIC_URL` | The address people use. Use `https://` for anything but localhost |
| `MYSQL_PASSWORD`, `MYSQL_ROOT_PASSWORD` | For the included MySQL. They are set when its volume is first created |
| `MYSQL_HOST`, `MYSQL_PORT`, `MYSQL_DATABASE`, `MYSQL_USER` | Only needed for a MySQL server of your own |

### Behind a reverse proxy

The app listens on `127.0.0.1:8080` without HTTPS. Put a proxy such as Traefik in front, allow WebSockets, and set `PUBLIC_URL` to the public address.

### Using your own MySQL 8.4

Create a database and a user with full rights on it, set `MYSQL_HOST` and the other variables, and start only the app: `docker compose up -d --no-deps app`. The app must be able to reach that server, so add both to a shared Docker network if it runs in a container.

### Backups

Back up the MySQL volume and the `data` volume together. `data` holds uploaded plugins and the keys that decrypt saved plugin secrets and sign-in cookies.

## Commands

| Command | Who | Does |
|---|---|---|
| `/pass` | Everyone | Shows current conditions at a pass |
| `/roads` | Everyone | Shows active alerts, for one road if you like |
| `/refresh` | Manage Server | Checks the DOT now, at most once a minute for all servers together |
| `/notify add`, `list`, `remove`, `test` | Manage Server | Chooses what is posted where |

## WSDOT details

- Without an access code, passes come from WSDOT's public map layer, which has no temperatures. With a free [access code](https://wsdot.wa.gov/traffic/api/), entered under **Plugins → Washington (WSDOT) → Settings**, temperatures and update times are added. If WSDOT refuses the code, the log says so and the public layer is used.
- A pass is shown as **Unknown** when WSDOT's text can't be read as a status or gives no restrictions. It is never assumed to be open.
- An alert counts as **Closed** only when WSDOT flags the road as closed. Headlines also say "closed" about ramps, overpasses and future work.

## Idaho details

- Passes, winter road conditions, weather-station temperatures, closures, incidents and construction come from Idaho 511. The public lists at [511.idaho.gov](https://511.idaho.gov) need no key.
- A free [developer key](https://511.idaho.gov/developers/doc) can be entered under **Plugins → Idaho (ITD) → Settings**. With a key, the documented API is used. If the key is refused, the log says so and the public lists are used. The rest of the bot keeps running.
- Lookout Pass, Fourth of July Pass, Lolo Pass and the other Idaho 511 passes can be chosen separately in `/notify add` and on the dashboard.
- A pass is **Unknown** when Idaho 511 has no current report. Dry is the only reading treated as open.

## Oregon details

- Passes, road and weather reports, chain requirements, incidents, closures and construction come from TripCheck. The public map feeds at [tripcheck.com](https://www.tripcheck.com) need no key.
- A free [TripCheck subscription key](https://apiportal.odot.state.or.us) can be entered under **Plugins → Oregon (ODOT) → Settings**. The key is sent as `Ocp-Apim-Subscription-Key`. If the key is refused, the log says so and the public feeds are used. The rest of the bot keeps running.
- Santiam Pass, Government Camp/Mt Hood, Siskiyou Summit, Willamette Pass, Cabbage Hill/I-84 Blue Mountains, Diamond Lake and Sexton Pass can be chosen separately in `/notify add` and on the dashboard.
- A pass is **Unknown** when TripCheck has no current report. Carry-chains is traction advised. Any "chains required" wording is chains required.

## Plugins

See [Writing plugins](docs/writing-plugins.md). A plugin runs with full access to the bot, including its token and database. Only install code you trust.

## Development

There is nothing to install besides Docker:

```bash
docker compose -f docker-compose.test.yml run --build --rm tests   # unit tests, and integration tests on MySQL
tests/browser/run.sh shots                                         # dashboard in a real browser, with a fake Discord and live DOT data
docker compose -f docker-compose.test.yml down
```

| Folder | Holds |
|---|---|
| `src/DotNotify.Sdk` | `IPlugin`, `RoadReport` and everything else a plugin uses |
| `src/DotNotify.Core` | Polling, change rules, message queue, plugin loader, database |
| `src/DotNotify.Web` | Dashboard, login and the Discord connection |
| `plugins` | Plugins that ship with the bot |
| `examples/SamplePlugin` | A plugin that uses every feature |

After changing the database model: `dotnet ef migrations add <Name> -p src/DotNotify.Core -s src/DotNotify.Core -o Data/Migrations`.
