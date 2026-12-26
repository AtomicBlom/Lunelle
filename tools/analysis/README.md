# Analysis tools

Tools for designing Lunelle's sounds: fitting patches to sounds, and measuring how near they come. None of this ships.
Unlike the synth, these tools may use outside packages.

`fit.cs` is a file-based app over a library, `lib/Analysis.csproj`. Run it from the repository root:

    dotnet run tools/analysis/fit.cs -c Release -- <command> ...

The design is in `docs/fitter.md`.

## Fitting a sound

    fit sound <reference> <outDir>

A **reference** is any of:

| Reference | What it is |
|---|---|
| `lead.wav` | A recording of a note, or a sample with its loop in a `smpl` chunk. |
| `bank.sf2#Strings` | A SoundFont's instrument, or a sample of it. `fit sf2 bank.sf2 inst` lists them. |
| `lead.target.json` | A target file, which another tool wrote (below). |
| `refsDir/kick` | A drum in a folder of references, beside its `refs.json`. |

`--kind pitched` or `--kind drum` says which it is. Left alone, it's told by its name, its loop, and whether it has a
steady pitch.

**A voice** is fitted two ways at once: as operators, whose wiring and ratios are searched along with their numbers, and
as one harmonic wave. **The operators win** unless every patch of them is further from the target than the wave by
`--harmonic-penalty` (0.75, about 4.5 dB a band): an operator's numbers can be turned by ear, a list of harmonics can't,
so the wave is a fallback. Of operator patches that sound alike, the one with fewer is chosen. It writes
`chosen.patch.json`, every finalist in `patches/`, and `index.html`, where they're heard beside the reference.

A target of more than one pitch is fitted with levels that follow the keyboard: one `keyLevel` for all the modulators, and
one for the heard operators above the lowest. A patch that's much louder at one end of
the keyboard than the other is charged for it: more than 3 dB from its own mean. The page and the log also say how far a note's
loudness is from the reference's, which isn't in the cost, since recordings are often levelled.

**Vibrato and tremolo** are measured from the recordings, not searched, and every patch of the fit gets them: where at least
half of the notes waver at one steady rate, at their middle depth. A player's slow drift doesn't count.

**Envelopes.** Of a struck or plucked target every operator gets a decay of its own, and one `keyDecay` for the heard
operators and one for the modulators say how much faster high notes die. Of a held one the search finds two attacks, the
heard operators' and the modulators', so a note can brighten as it starts; but only where the recordings have their
attacks. Many are cut to start at full level, and then there's nothing to read an attack from: the log says "its attack
not in the recordings", and the target's own envelope is used as it is.

**Soft and loud.** Where a target file gives its notes a `velocity`, more than one of them, each is played at its own, and
how far each operator and the filter follow it is found too: a modulator that does brightens a loud note. If the loud
recordings are louder by 3 dB or more, they haven't been levelled, and how much louder the patch gets counts as well.

**What's struck or plucked** (its envelope falls to nothing while it's held) is also fitted, with `--open`, as what rings: a
short tap driving a bank of resonances (Lunelle's `modes`), each with a ratio, a level and a decay read off the recordings
and then tuned. The ratios needn't be whole, as a glockenspiel's aren't, and each overtone dies in its own time. These
patches ring on after the note is let go. They stand beside the operator patches and the better one is chosen, each mode
charged as an operator is. A struck note's cost is taken at four moments, from the strike to 0.6 s after it, with each
partial at its true frequency, in the search and for the finalists alike. A held note with its attack is judged at five, over
its first half second.

**Noise** is put to the nearest patches last, with `--open`: a breath or a bow under a held note, a knock (a third of a second
at most) at the front of a struck one, white, pink, or white through one broad resonance. It's kept where the patch is nearer
with it by more than it's charged as a part. A held note's noise is judged band by band from the gaps between its harmonics,
too little counting as much as too much, half as heavily as its tone.

Every patch gets the `gain` that has its loudest note peak at half of full scale, so fits stand beside each other and none
clips.

The cost over several notes is their root mean square, so one bad note isn't hidden by the easy ones. The page has each
note's own cost under its player.

| Option | |
|---|---|
| `--notes 48,60,72` | The MIDI notes to fit a sample at. By default its root and the octaves either side, or its instrument's zones. |
| `--open` | Lets the search leave the YM2612's eight algorithms and four sines: one to eight operators wired any way, sines, saws and pulses, and a filter over them. |
| `--prior p.json` | Starts from a style: `fit prior p.json <patchDir> ...` learns one from a folder of patches. |
| `--rounds n`, `--searches n`, `--seed n` | How long a search runs (12), how many there are, each from its own start (3), and the seed (1). One search can settle on a middling structure. |
| `--harmonic-only` | The wave alone, with no search. |
| `--stage snes` | Judges every patch as a SNES would play it (below). Off by default. |
| `--sample-rate hz` | For `--stage` with a plain recording: the rate the console played the sample at for that note. |

**`--stage snes`** is for a sound that came from a SNES, not for a sample pack. The chip plays a sample at the rate its note
takes and smooths it as it goes, which dulls its top and adds faint images above. Without the stage a patch has to imitate
that; with it, each patch is sampled and played the same way before it's compared, so the patch itself keeps the brightness
the console's sample had. What's saved is the patch without the stage, and the page has both to hear. The stage can't hear
above half the sample's rate, so a patch that's louder up there than just below is charged for it.

A WAV with a loop, or a SoundFont's instrument, is taken as the sample itself, and is played through the stage too. A target
file, or a recording, is taken as already heard from the console. A target's notes can say their `sampleRate`; otherwise it's
worked out from its loop. The stage has no BRR noise and no echo, and it's for voices only.

**A drum** is fitted by a template: `--template kick`, `tom`, `snare`, `snare-thud` or `timpani`, or `--modes 117,174,...`
for a struck body's measured partials. Without one, it's the template its name says, or the best of them all.
`--gens`, `--pop` and `--seed` set the search. It writes `<piece>.patch.json`, `.fit.json`, `.wav` and its score `vs-<piece>.*`.

## The other commands

| Command | What it does |
|---|---|
| `judge <reference> <patch.json> ...` | Scores patches as a voice's fit would, without fitting: to compare fits made at different times. |
| `score <reference> <candidate.wav \| patch.json> <outPrefix>` | Scores a candidate drum: `outPrefix.json`, `.console.wav`, `.clean.wav`. |
| `rescore <analysisDir> <set>` | Scores a set (`drum-scores/<set>`) again, with the current measures. |
| `page <analysisDir> <set[=label]> ...` | The drums' listening page, `drum-refs/listen.html`: each reference beside each set. |
| `prior <out.json> <patchDir> ...` | A style prior from a folder of patches. |
| `sf2 <file.sf2> [inst \| samples \| extract <regex> <outDir>]` | A SoundFont's contents, or its samples as WAVs. |
| `play <projectDir> <song> <out.wav> [--export name] [--compare ref.wav]` | Renders a project's song (or `--all` of them into a folder), and compares it with a recording. |
| `check [--midi n] [--patch p.patch.json]` | The search's fast path against Lunelle, harmonic by harmonic. |

A drum is scored clean and after a console-style degrade (held at the sample's rate, 8-bit): its spectra and band
envelopes, the attack, the body's waveform below 1 kHz, the first 20 ms' level, and the low partial's pitch. The doc
comments in `lib/DrumScore.cs` say what each measures.

## Handing it a sound from another tool

A tool that reads some other format references `lib/Analysis.csproj` and builds a `Target` (or a `Reference`, for a
drum), or writes a target file for `fit sound`:

```json
{
  "format": "fit-target/1",
  "name": "lead",
  "envelope": "adsr 0.002 0.1 0.8 0.02",
  "hold": 0.6,
  "notes": [ { "midi": 60, "wav": "lead-c4.wav" }, { "midi": 72, "wav": "lead-c5.wav" } ],
  "loop": { "wav": "lead-loop.wav", "period": 64 }
}
```

Each note is held for `hold` seconds under the envelope. A note's `sampleRate` (optional) is the rate its sample's frames
were played at, for `--stage`. Its `velocity` (optional, over 0 to 1, and 1 if it's not given)
is how hard it was played. `loop` (optional) is the sample's loop and its fundamental's
period in it. `Target.Save` writes one.

## Tests

`tests/` (TUnit) is in the solution, so CI runs it. Its sounds are made in the tests, so it needs no recording.
