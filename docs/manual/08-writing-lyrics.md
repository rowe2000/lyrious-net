# Writing lyrics and chords

## The song editor

Open a song and press the **pencil** (or Ctrl/⌘+E) to edit it. Ctrl/⌘+S saves.

At the top are the song's **name**, **artist**, **tags**, and its **tempo**, **beat**, **playing key**
and **original key**. Tab goes from one to the next. Below them is the **lyrics** box.

- The tempo can have two decimals, e.g. 92.5.
- The chords show as you play them (in the playing key, with your transpose or capo), and are saved
  in the song's original key. Changing the key keeps your capo or transpose on the key you play.
- The tools above the lyrics box move all chords (or the selected ones) a semitone down or up with
  **−** and **+**, and switch bar marks between relative and absolute.
- An empty lyrics box shows **Find online…** above it.

## Your own version of the lyrics

The group's lyrics are shared. You can also keep **your own version** of a song's lyrics, which only
you see: the editor offers to start yours as a copy of the group's. The **Mine** / **Group** button on
the lyrics page switches between them.

## Chords

Write chords in brackets inside the text, just before the word they belong to:

```
[G]Blackbird singing [C]in the dead of [G]night
```

The chords are shown above the words. This is the [ChordPro](https://www.chordpro.org) format, used
by many songbook apps.

## Headings and text

| Write | Shown as |
|---|---|
| `# Title` | heading 1 (the largest) |
| `## Verse` | heading 2, e.g. Verse and Chorus |
| `### Bridge` | smaller headings (up to `######`) |
| `**bold**` or `*bold*` | **bold** |
| `_italic_` | _italic_ |

Their colours can be changed in Settings › Colors.

## Directives

ChordPro directives in braces, alone on a line or several on one (`{c: Intro} {c: Riff x2}`):

- `{c: text}` (also `{comment:}`, `{ci:}`, `{cb:}`, `{highlight:}`) shows a note.
- `{capo: 2}` shows "Capo 2".
- `{soc}` … `{eoc}` (or `{start_of_chorus}` … `{end_of_chorus}`) indents a chorus with a bar beside
  it; `{chorus}` shows "Chorus".
- `{sot}` … `{eot}` (or `{start_of_tab}` … `{end_of_tab}`) shows guitar tab in a fixed-width font.

## Time and bar marks

Marks make the lyrics scroll exactly with the song. They aren't shown on the lyrics page.

- `[1:23]` at the start of a line: this line is sung 1 minute 23 seconds into the song.
- `[12]`: this line starts at bar 12, counted with the song's tempo and beat.
- `[+4]`: four bars after the previous mark. A `|` in a line is one bar on.

Between marks, the lyrics scroll evenly.

**The quick way:** while the song's sound file plays, Ctrl/⌘+click a line to mark the bar it starts
at.

In the editor, tags in brackets are dimmed and marks are in the highlight colour. A click inside a tag
selects it.

## MIDI tags

`[midi: …]` tags at the start of a song send MIDI when the song is chosen. See [MIDI](12-midi.md).

## The group's lyrics header

A group can have a **lyrics header** (Settings › Group settings), shown at the top of every song. The
song's details go in with `$songname`, `$artist`, `$key`, `$tempo`, `$beat` and `$tags`; `[$key]` is
the key as a chord, transposed with the song. For example:

```
# $songname
$artist · [$key] · $tempo bpm
```

Songs without lyrics show it too, with "There are no lyrics…" and **Find online**.
