# Hosting your own Legions world

The Legions Server Tool runs an Asheron's Call 2: Legions world with your own rules. Your players join it with AC2ModL, using **Join a private world…**.

Every world keeps its own accounts. Each player signs in with an account name and a PIN code. The world stores only a check value made from each PIN, never the PIN itself.

## What you need

- A Windows PC, or a rented Windows server, with the .NET 10 Desktop Runtime.
- The Legions world data. AC2ModL prepares it from your copy of the game: open AC2ModL, go to **Settings**, and get **Legions world data**. The tool finds it by itself.
  - On a rented server, copy that folder from your own PC: `%LOCALAPPDATA%\AC2ModL\servers\legions-world\dats`. Then choose it when you make the world.
- Keep the tool's `server` folder beside the tool. It holds the Legions world engine.

## Make a world

1. Press **NEW WORLD…** and give your world a name.
2. Choose how the world starts:
   - **The Legions world as it comes**, or
   - **A World Craft 3 world**. Its places, creatures, weather and starting points become your world's from the first start. In World Craft 3, press **Save to AC2Worlds…**: the world is saved in the `AC2Worlds` folder on your desktop, and the tool lists it here. (You can also pick any `world-craft.json` file.)
   - Later, **LOAD WORLD…** puts another World Craft 3 world into a world you already host. Its characters, accounts and rules stay; the World Craft edits it had are kept in its `craft-backups` folder. A running world takes the new one within 2 seconds.
3. In **RULES**, set:
   - the max level (1 to 150; the game's own is 50);
   - the experience and craft experience rates;
   - the level and gold new characters start with;
   - the most players online, and the most characters per account;
   - who makes accounts (players register themselves, or you add them);
   - who may use the test commands (`@xp`, `@gold`, `@item`, `@goto`…): nobody, your admin accounts, or everyone.

   Press **SAVE RULES**. The rules take effect each time the world starts.
4. In **ACCOUNTS**, add an account for yourself and tick **admin** if you want the host's commands in game chat.
   - If you add the accounts yourself, add one for each player here and tell them their PIN code.
5. In **HOSTING**, choose who can join (below), then press **START**.

## Who can join

### Only this PC

Use this to try your world. Nothing on your network or the internet can reach it.

In AC2ModL on the same PC, join with the address `127.0.0.1:<bridge port>` (shown in HOSTING) and the server code.

### Your home network (LAN)

1. Choose this PC's network address in **HOSTING**, for example `192.168.1.20`.
   - If the PC is on the network twice (wired and Wi-Fi), choose the wired one.
2. Press **ALLOW THROUGH FIREWALL**, or allow the tool when Windows asks.
3. Press **START**, then **CHECK THE PORT**.
4. Players on your network join with `<your address>:<players' port>` (for example `192.168.1.20:9450`) and the server code.

### The internet, by IP address, from your own PC

1. Press **FIND** next to the public address to see what the internet calls your network.
   - If the address begins with `100.64` to `100.127`, your internet provider shares one address among many homes ("carrier-grade NAT"). Players can't reach you that way. Use Cloudflare instead (below).
2. Open your router's settings page. It is often `http://192.168.1.1` or `http://192.168.0.1`. Find **Port forwarding** (also called **Virtual server** or **NAT**).
3. Forward **TCP** port `<players' port>` (for example 9450), using the same number outside and inside, to this PC's network address.
4. Press **ALLOW THROUGH FIREWALL**.
5. Press **START**.
6. Players join with `<public address>:<players' port>` and the server code.
7. Test from outside your home, for example with a friend, or a laptop on a phone's hotspot. Many routers don't let a PC at home reach its own public address, so a test from inside can fail even when everything works.
8. Your public address can change. If players can't join one day, press **FIND** again, or give them a dynamic DNS name that follows your address.

### The internet, by IP address, from a rented server (VPS)

1. Copy the tool folder (with its `server` folder) and the world data folder to the server. Make the world there.
2. In your provider's control panel, allow incoming **TCP** port `<players' port>`. This setting is usually called the firewall or "security group".
3. Tick **This PC is a rented server**, and press **ALLOW THROUGH FIREWALL** for Windows' own firewall.
4. Type the server's public IPv4 address in **HOSTING**. Your provider shows it, or press **FIND**.
   - A name of your own works too: point its DNS **A** record at that address. If you use Cloudflare for the name, set it to **DNS only** (grey cloud).
5. Press **START**. Players join with `<address>:<players' port>` and the server code.
6. Leave the tool running. With Remote Desktop, close the window to disconnect; don't sign out, or the world stops.

### The internet, through a Cloudflare tunnel

This needs no router, no port forwarding and no firewall rule. It also works when your provider shares your address.

**Quick tunnel** (no account):

1. Press **DOWNLOAD CLOUDFLARED** once. This is Cloudflare's own program; AC2ModL's copy is used if you already have one.
2. Choose **A quick tunnel**, then press **START**.
3. The tool shows an address like `word-word-word.trycloudflare.com`. Players join with that name and the server code.

The address is new each time the world starts, so tell your players the new one.

**Your own Cloudflare tunnel** (your own name, the same every time):

1. Put your domain on a Cloudflare account. The free plan works.
2. In Cloudflare, go to **Zero Trust**, then **Networks**, then **Tunnels**, and choose **Create a tunnel** (Cloudflared). Name it.
3. Copy its token: the long text after `--token` in the install command Cloudflare shows. You don't need to run that command; the tool does it.
4. In the tunnel, add a **public hostname**, for example `play.example.com`. Set Service to **HTTP** and URL to `localhost:<bridge port>` (the bridge port is shown in HOSTING).
5. In the tool, choose **My own Cloudflare tunnel**, paste the token and type the hostname. The token is kept encrypted for your Windows account.
6. Press **START**. Players join with `play.example.com` (no port) and the server code.

## How players join

1. In AC2ModL, press **Join a private world…**.
2. Type the address and the server code, or paste the whole join link (**COPY JOIN LINK** in HOSTING).
3. Press **REGISTER** to make an account on your world (if your rules let players register), or **SIGN IN…** with the account you gave them.
4. Press **PLAY LEGIONS**. Keep AC2ModL open while playing.
5. To go back to the main world, press **Back to www.mod-ac2.net**.

## Keeping it safe

- The server code says which world a connection is for; each account's PIN code guards that account. Ten wrong PINs in ten minutes block that address for a while, and one address can make only a few new accounts an hour.
- **NEW CODE** gives the world a new server code; the old one stops working, so tell your players the new one.
- Choose **I add the accounts** in RULES if only people you know should play.
- The world itself listens only on this PC. Players reach it only through its bridge, after their PIN is checked.

## When something is wrong

- **ACTIVITY** shows what the world, its bridge and the tunnel say.
- The `logs` folder in the world's folder (**OPEN FOLDER**) keeps it all.
- *"The port is taken"*: another program or world uses it. Choose other ports in HOSTING.
- *"The host refused the connection"* in AC2ModL: the server code is wrong or old. Copy it again.
- Players on the internet can't connect: check the router rule, Windows Firewall, the public address, and carrier-grade NAT (above), then test from outside your home.
