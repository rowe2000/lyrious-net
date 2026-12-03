# MIDI

Lyrious can send MIDI to your keyboards, sound modules, effects and lights, so each song gets its
sounds and scenes when it's chosen.

MIDI is off until you turn on **Use MIDI** in Settings › MIDI. It's yours on all your devices. In the
web app, MIDI works in Chromium browsers (Chrome, Edge) and Firefox, which ask you first; Safari has
no MIDI.

## MIDI tags in songs

`[midi: …]` tags at the start of a song's lyrics are sent when the song is chosen:

```
[midi: MSB63, LSB0, PC20@1]
```

| Command | Sends |
|---|---|
| `PC20` | program change 20 |
| `CC7:100` | control change 7 with value 100 |
| `MSB63`, `LSB2` | bank select (CC 0 and CC 32) |
| `@2` after a command | on channel 2 (channel 1 if left out) |

Only tags at the start of the song are sent. The lyrics editor points out what can't be sent.

## MIDI expressions

Expressions are your own shortcuts for MIDI commands (Settings › MIDI). For example, an expression
`MODX` with the parameters `bank=0, program` and the output `MSB63 LSB{bank} PC{program}@1` is used in
a song as:

```
[midi: $MODX.0.20]
```

A value left out uses the parameter's default.

## Commands for every song

In Settings › MIDI you can also set commands sent for **every** song: when it's chosen, when it starts
playing, and when it stops.

## The MIDI popup

While MIDI is on, the play toolbar has a **MIDI** button. Its popup:

- **Keyboard sounds**: read the user sounds of a Yamaha keyboard (YC, CK or MODX) over MIDI, and choose
  the one the song is played with. The choice is yours only, and sent whenever the song is chosen.
- **Learn MIDI tags from the keyboard**: while checked, the sound you choose on your keyboard (its bank
  and program, and the controls your expressions use) is saved as a MIDI tag at the start of the open
  song's lyrics, written with your expressions where they fit. Pedals and wheels aren't learned.
- **Routing…**: opens MIDI routing.

## MIDI routing

MIDI routing sends what comes in on MIDI inputs out on MIDI outputs, e.g. a keyboard to a sound
module. The inputs are on the left and the outputs on the right:

- Drag from an input to an output, or tap one and then the other, to route them.
- Click a line to remove the route.
- Devices with the same name are numbered, told apart by where they're connected.
- Devices that are unplugged, or weren't there at start, are shown dimmed and can't be routed until
  they're back. A ✕ forgets one that no route uses.

Your routes are kept on all your devices.

## Yamaha transpose

Settings › MIDI › **Transpose to Yamaha keyboards** sets the keyboard transpose of the chosen keyboards
(MODX, YC, CK) to your transpose or capo for each song.
