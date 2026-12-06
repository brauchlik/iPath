# coturn for iPath's room audio (optional)

The audio in a case room goes **directly between the browsers** (WebRTC). Most networks allow that. A **TURN relay** carries the audio for the people whose network does not
(strict firewalls, some mobile networks). It is optional: with no TURN server the audio works for everybody whose network allows a direct connection, and a STUN-only list is enough
to show the Join audio button (STUN only helps a browser find its own public address).

**coturn may run on a different host than iPath**, and normally should: it needs a public address and a range of UDP ports, iPath does not. iPath only needs the TURN address and the shared secret
in its configuration; coturn needs nothing of iPath. `deploy/compose.coturn.yml` is a complete compose file of its own for that host.

## Start it

```
cd deploy
cp coturn/turnserver.conf.example coturn/turnserver.conf
cp coturn/coturn.env.example coturn/coturn.env      # replace every <...>; openssl rand -hex 24 makes a secret
docker compose -f compose.coturn.yml --env-file coturn/coturn.env up -d
```

Both copied files stay on that host (they are not committed). `coturn.env` holds the shared secret, the realm, the **external address** (a host behind NAT, such as a VM whose public
address is forwarded to it, must say `PUBLIC/PRIVATE` or coturn announces an address nobody can reach) and the relay range.

## Firewall

Forward or open to this host, and nothing else:

| Port | Protocol | What |
|---|---|---|
| 3478 | UDP and TCP | the TURN listener (TCP is the fallback for networks that block UDP) |
| 49160-49200 (`TURN_MIN_PORT` to `TURN_MAX_PORT`) | UDP | the relays, one port per relayed stream |

## Tell iPath

In iPath's environment (`ipath.env`, or the stack variables), next to an optional public STUN line:

```
Rooms__Audio__IceServers__0__Urls=stun:stun.example.org:3478
Rooms__Audio__IceServers__1__Urls=turn:turn.example.org:3478?transport=udp,turn:turn.example.org:3478?transport=tcp
Rooms__Audio__IceServers__1__Secret=<the TURN_SECRET value>
```

A public STUN server shows the participants' IP addresses to its provider; no audio passes through it. Your own coturn is both STUN and TURN, so line 0 can be left out.
Credentials for the TURN lines are made by iPath per member and expire after `Rooms__Audio__CredentialMinutes` (60 by default; a relayed call longer than that may drop and is joined again, so raise it for long sessions); the secret never reaches a browser.

## Safety notes

- **UDP relays only** (`no-tcp-relay`). Without it anyone holding a credential (every member or guest of a live room can get one) could use the server as a TCP proxy to any public address. `?transport=tcp` in the TURN address is unaffected: that is how a browser reaches the server.
- **The relay refuses peers it must never reach** (`denied-peer-ip`): private, loopback, link-local, carrier-grade NAT, documentation and reserved IPv4 ranges, and the IPv6 equivalents (IPv4-mapped, NAT64, 6to4, Teredo, unique-local, link-local, site-local), so it cannot be used to reach the network it sits in. coturn takes **ranges** (`a-b`), not CIDR masks (a mask is refused at start and then denies nothing), and the unspecified address `::` must not be listed (it makes coturn refuse every IPv4 peer).
- **It also refuses its own address.** `compose.coturn.yml` adds the public part of `TURN_EXTERNAL_IP` and every address in `TURN_DENY_IP` as denied peers when the container starts, so a relay cannot be pointed back at this host or, through the firewall, at what sits behind it. A host that has its public address itself (no `TURN_EXTERNAL_IP`) must name it in `TURN_DENY_IP`.
- For a test between people who are all on one private LAN, add one `allowed-peer-ip=` line for that LAN to `turnserver.conf` (the comment in the file says where) and remove it afterwards.
- No remote command line (`no-cli`), no multicast peers, small quotas (12 allocations per credential, 120 in all: a relay for a handful of people).
- **What coturn knows and logs.** coturn sees the network addresses of everyone it relays for and writes them, with the credential's user name (`<expiry>:<member id>`, no person data), to the container's output; keep that log as long as you keep any access log, no longer. **The shared secret is in the container's environment** (it is passed in `coturn.env`, appended to a temporary config inside the container, and is visible to anyone who can run `docker inspect` or read `/proc` on that host): keep `coturn.env` at mode 0600 and treat the host as holding the secret. Anyone with the secret can mint credentials, so change it (and iPath's copy) if it leaks.
- Do not run it on a host whose public interface you did not mean to expose; for a local try-out set `TURN_LISTEN_IP=127.0.0.1` in `coturn.env`.
