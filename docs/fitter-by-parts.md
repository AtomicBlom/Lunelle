# Fitting by parts

A plan for the patch fitter ([fitter.md](fitter.md)), from an experiment that worked. Seven single notes were written by
hand from graphs of the recordings, as ordinary Lunelle patches. A listener who had turned down every fitted patch of the
same notes said six of the seven were hard to tell from the recordings; the seventh, a section's pizzicato, was not
there yet. This is what was different, and what the fitter should take from it.

## What went wrong before

**The score asks for one frozen moment.** A held note's tone is read once, from 0.1 s on, and a copy is charged for how
far it is from that. A real note doesn't stay there. This is the distance (bands and brightness) from that one reading,
taken again from 0 to 0.4 s later:

| Note | +0 | +0.1 | +0.2 | +0.3 | +0.4 |
|---|---|---|---|---|---|
| Cello, the recording itself | 0 | 0.66 | 2.56 | 3.75 | 3.91 |
| Cello, the fitted patch that was turned down | 0.24 | 0.24 | 0.23 | 0.25 | 0.22 |
| Cello, the patch by hand that was accepted | 2.32 | 1.85 | 3.12 | 2.83 | 2.86 |
| Flute, the recording itself | 0 | 0.78 | 0.84 | 0.99 | 0.86 |

The recording loses to a copy that stands still. In the full score the turned-down cello, clarinet and violin are at 0.61,
0.41 and 0.50, and the accepted ones at 2.77, 0.76 and 0.84. A longer or cleverer search only finds a stiller patch.

**It has blind spots, and a search puts things in them.** A trial score counted nothing below 0.7 of the note's pitch: the
search put an 85 Hz boom there, 10 dB over the note. One number also can't say *what* is wrong.

**It charges for the parts a real sound needs.** The accepted piano is the better one by the plain score (0.25 against
0.58) and the worse one once its resonances are charged for (1.45 against 0.74).

**It searched for what can be measured.** A piano harmonic is two dying tones: two levels, two times and the beat between
them. Measured one harmonic at a time they come within 0.1 to 0.5 dB for the eight loudest, all 26 in about four seconds. Searched for all at
once, against one number, they were never found.

## How a patch is built instead

Measure each part, write it as operators, and look at (or measure) that part alone. Search only for what's left.

**Struck and plucked**
1. Each harmonic by itself: its frequency (they stretch sharp), then one or two dying tones fitted to its level through
   the note. Written as `modes` at ratios, rung by a `level` of about a millisecond.
2. The two tones of a harmonic start together or opposed: the sign of a mode's level. That is what puts its dip where it is.
3. Turn the harmonics' signs so that the strike's own push cancels, or the click is heard through the modes.
4. What isn't harmonic in the first 0.1 s is the body: a dozen or so fixed `modes`, short. It is not noise. Noise there is
   what made the piano "breathy rather than a hit".
5. More than one rise in the harmonics' levels means more than one player: a pluck each, late (the envelope's `delay`) and
   detuned. Solve for them rather than guess: each harmonic's tones by matrix pencil, then the moments and each tone's share
   by matching pursuit over the tones and the possible moments, a linear problem. Each moment is weighed by how loud the band
   is about then, or the quiet players and the tail are ignored, and kept to a quarter of a millisecond: a whole one is
   nearly half a cycle at 440 Hz. Before the envelopes had a delay, a `level` that ramped up and dropped stood in for one,
   and its thump, its clicks and the noise swelling with it were each heard and turned down.
6. **What rings between the harmonics.** A plucked section's bodies and room ring on through the whole note at tones that
   aren't the note's. The harmonics can be within 5 dB from then on and the copy still be turned down, with this dying 11 to 35 dB too
   soon after 160 ms. Fixed modes rung by the plucks, and noise through short wide modes dying as slowly as the room.
7. **Strings nobody plucked.** Instruments with open strings ring them in sympathy: here at 392 and 786 Hz, a violin's open
   G's second and fourth harmonics, for 2 to 4 s against the note's 0.4 to 0.8. Quiet (46 dB down at 350 ms), but they
   outlast the note and beat with it. They show as the pitch swinging fast and steadily through the tail where the copy's
   lies flat, a graph to read before any level. The matrix pencil over the tail alone (0.35 to 0.65 s) gives each one's
   pitch and decay. They stay at the same frequencies whatever is played, so they are `fixed` modes.
8. **When the noise starts, and whether it is noise.** Its level between the harmonics can match on average and still be
   heard as a swish: it swelled for 70 ms before a pluck where the recording is silent. Compare its level every 20 ms from
   the start, and how flat the fine spectrum is (noise reads about -3 dB, a crowd of dying tones far lower).
   Where the recording fades into a crowd of tones, noise at the same level is still heard as hiss: the one accepted dies in
   0.3 s where matching the level asked for 0.45 to 0.6, 7 to 13 dB under the recording by 0.25 s on.

**Bowed and blown**
1. The mean level of each harmonic over the whole note, not at one moment.
2. The pitch through the note: vibrato's rate and depth, and the slow wander left (noise rung through a mode at about 1 Hz,
   as a phase modulator).
3. **The movement has one cause.** The pitch moves, and passes through a room's narrow resonances, so each harmonic rises
   and dips at its own moments. Fixed `modes` ringing 0.3 to 0.6 s beside the harmonics do it, with some of the space send.
   Random wavering of each harmonic by itself was turned down every time, though its amount was right: it has no cause.
4. The start: these were at full level with every harmonic there within 10 ms. A copy that swells over 30 to 80 ms sounds blown.
5. The noise between the harmonics in six or so bands, matched band by band: noise through short, wide `modes`.
6. The steady tone was a `harmonics` wave at the measured levels. This is the one place the present search does well (0.2 for
   a still tone), so its operators belong there, with the movement, room and noise put round them. Tried on three notes with
   patches that had been turned down (three or four sines each): by the graphs they then move as the recording does. The
   slow wander has to bend every sine by its ratio, modulators too, or the tone changes as it wanders. Not yet judged by ear.

## The score

Kept for ranking and for the last adjustments, not for finding the patch.

- **A recording must beat every copy of it.** Score it against itself a moment on: what that costs is the allowance for
  movement, and nothing a copy gains under it counts. Compare a harmonic's mean, how much it moves, how fast, and how it
  follows the pitch; never its level at one time.
- **Nothing unheard.** Every band from 20 Hz up is counted, or a part of the sound is explicitly excused.
- **Several numbers, each with a name**: harmonics' levels, movement, start, noise by band, body, pitch, clipping. A patch is
  only as good as its worst.
- **Complexity charges what a person has to turn**, not what was measured: thirty measured modes are one part, "the strings".
- **It has to agree with the listening so far** before it is used: the six accepted patches ahead of the turned-down ones, and
  exact harmonics held still behind the same harmonics moving.

### Tried on what has been listened to

Each part against the recording in dB. "Itself" is the recording's first half against its second: the allowance.

| | Harmonics' levels | Movement | Start |
|---|---|---|---|
| Violin: itself / turned down / bow model / accepted / with operators | 2.4 / 2.1 / 4.1 / 0.2 / 3.0 | 0.8 / **3.5** / 1.3 / 0.9 / 1.0 | - / 2.2 / **8.7** / 2.2 / 2.0 |
| Cello: the same | 3.4 / 2.4 / 5.3 / 0.3 / 4.2 | 1.6 / **3.9** / 0.9 / 1.9 / 1.9 | - / 7.6 / **14.6** / 8.8 / 7.6 |
| Clarinet: the same, with a reed model | 1.4 / 2.6 / 4.3 / 0.1 / 4.5 | 1.1 / 1.3 / 1.5 / 0.8 / 0.7 | - / 3.1 / **11.8** / 3.7 / 3.6 |

The levels alone, which is what the search asks for, don't tell the turned-down ones from the accepted. The movement does
for the strings, the start does for the blown models, and for the clarinet it's the noise: 13 dB too much above 7 kHz.
"With operators" was judged to largely hold up, so levels a few dB over the allowance can be forgiven when the rest is right.
Its cello has 14 to 21 dB too little noise above 2 kHz, since the search's low-pass filter came with its operators and
swallows the bow: the noise has to go round that filter.

## Pictures

`look` draws a recording beside a copy: spectrograms of the note and its first 0.12 s, the spectrum of the middle and the
start, sixteen harmonics' levels through the note, the loudness, the pitch, the first waveforms, and the noise between
harmonics in six bands. Every complaint made by ear was plain in it ("a bottle blow": the slow start and the noise; "low-passed":
nothing over 5 kHz). The fitter should write one for every patch it proposes, for a person or a model to look at.

## Across the keyboard

Not done yet: everything above is one note. The way in is that the source moves with the note and the body doesn't, so a
harmonic's level is *source at its number* plus *body at its frequency*, in dB. Several notes sample the same body at
different frequencies, which makes it a linear problem to solve, not a search. The narrow resonances were placed for one
pitch each; for all of them, either many more or the space send has to do that work.

## What Lunelle lacks for this

- A damper: `modes` ring on after the note is let go, so a piano can't stop.
- More resonances an operator than 8, for a body or a room dense enough to serve every pitch.

## Order of work

1. Check the new score's parts against the listening so far.
2. `look`, as a command of the fitter.
3. The struck method, then a second note of the same instrument.
4. The held method, with the search's operators as its steady tone, then a second note.
5. Source and body over several notes; then velocity.
