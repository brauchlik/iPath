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
Credentials for the TURN lines are made by iPath per member and expire (60 minutes by default); the secret never reaches a browser.

## Safety notes

- The relay refuses peers on private, loopback, link-local and reserved addresses (`denied-peer-ip`), so it cannot be used to reach the network it sits in. For a test between people who are all on one
  private LAN, add one `allowed-peer-ip=` line for that LAN to `turnserver.conf` (the comment in the file says where) and remove it afterwards.
- No remote command line (`no-cli`), no multicast peers, small quotas. coturn logs to the container output.
- Do not run it on a host whose public interface you did not mean to expose; for a local try-out set `TURN_LISTEN_IP=127.0.0.1` in `coturn.env`.
