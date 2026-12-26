# The fitter, from drum templates to voices it designs

Status: **partly built** (see "Built so far" at the end). Grows `tools/analysis/lib/DrumFit.cs` (the drum templates, the judge and differential evolution)
into a fitter for any sound: drums, sustained tones, Mega Drive and SNES voices, recordings.

## What it is for

Converting is exact when there's chip data (SMPS's voice registers, an SPC's envelopes), and the fitter is not needed
there. It is for crossing from one kind of sound to another:

- a sample (a recorded or drawn waveform) as a Lunelle patch, with operators to turn;
- a recording, or a Mega Drive drum played from samples, as a synthesised one;
- a new voice in a style, close to a reference without copying it.

The last is what writing music in a console's style needs most, so the fitter's result is a **palette**: the best
patch it found for each kind of difference from the target (brighter, softer attack, fewer operators), heard side by
side, not one winner.

## 1. Measures: what the ear hears

`DrumScore`'s measures stay for struck sounds. Every fit adds measures on the ear's own scales:

- **Bands shaped like the ear's**: ERB bands, each band's level in dB, over time. Linear FFT bins weight the treble's
  detail and hide errors low down.
- **The attack weighted apart**: the first 50 ms at a fine step. Listeners misname instruments whose attacks are cut
  off: the attack is most of what makes a sound itself.
- **The three dimensions listening tests find**: brightness (the spectrum's centre), attack time, and how much the
  spectrum moves (spectral flux), each compared directly.
- **Masking**: a partial more than about 25 dB under a loud neighbour inside its band counts for little.
- **Several notes**: a voice is scored at the notes it plays (an SPC's log or a VGM's stems give them), not at one: a
  patch fitted at C3 can be harsh at C5.
  Their costs are taken together as a root mean square: the highest notes have few harmonics and nearly always fit, and an
  average lets them hide a middle one that doesn't.
- **Open structures** start half from the YM2612's algorithms and half wired at random. Neither start fits better than the
  other on average; what matters is that a changed structure keeps its parent's numbers, and enough rounds.
- **Several searches**: each breeds from one set of survivors and can settle early, so a fit runs three from starts of
  their own, and chooses among what all of them found.
- **Motion**: a vibrato's and a tremolo's rate and depth are read off the recordings (`lib/Fit/Motion.cs`) and given to
  the patch. Without them a held note is dead still, which no player is.

A **judge** is a weighted set of these, chosen by what the target is:

| Target | Judge |
|---|---|
| Struck | Today's: degraded spectra and bands, attack, body waveform, early level, pitch track; plus the ERB bands |
| Sustained | The steady tone's harmonics in ERB bands at each note, the attack, the envelope's fall |
| Either, as a check | A multi-resolution spectral loss: short windows for the attack, long ones for the tone |

The judge's weights are checked against listening, not trusted: each new judge is first run on pairs whose ranking
we have heard (the drum measures have disagreed with the ear).

### The one-period fast path

Once a note settles, a patch whose operators sit at whole-number (or half) ratios, with no noise, repeats once per
period of its fundamental. Its tone is one period: rendered at 1024 or 2048 points with the envelopes held at their
sustain, then one FFT gives every harmonic's level. That is about a thousand times cheaper than rendering seconds of
audio through a chip, so sustained fits score the steady tone this way and render through Lunelle only for the attack
and the finalists. It needs Lunelle's operator maths reachable on its own (a sine's phase modulation, feedback, saw and
pulse), or a copy of it checked against Lunelle by a test.

The envelopes are held at what Lunelle leaves of them over the stretch a note's tone is read from, so a struck patch's
modulators count as far fallen as they are by then.

One period has nothing between its harmonics, so the path expects noise instead of hearing it (`lib/Fit/Noise.cs` measures
it in the finalists): the share of samples where an operator's phase moves over half a turn, which come out as aliases,
and how far the last period is from the one before, which feedback too deep to settle makes. Over 260 random patches
this follows what Lunelle plays (a correlation of 0.92), and it erred towards caution.

## 2. Genomes: a patch's structure as data

A `Template` today is code that turns numbers into a patch. A **genome** is the structure as data, and works out its
own numbers:

- **Operators**, in order: a kind (`sine`, `saw`, `pulse`, `noise`, and the combinations of §5), a **ratio gene**,
  an envelope family (struck, ADSR, ADSR with a fall, gate), and whether it feeds back on itself.
- **Edges**: one operator acting on a later one, as phase modulation (today's `modulatedBy`), or the other kinds §5
  adds. Only earlier to later, which is Lunelle's rule: every genome is a valid patch, and rewiring can't make a loop.
- **Heard operators**, the filter, a pitch drop, vibrato.
- **The keyboard**: where the target has more than one pitch, how many decibels an octave the modulators' levels change,
  and the upper heard operators' (Lunelle's `keyLevel`). Two numbers, whatever the operators, searched with the levels at
  the target's middle note. Real instruments are mostly purer the higher they play.
- **Locks**: genes the search may not change. A drum template is a genome with its structure locked, so every template
  today becomes one, and must still fit to the same score.

### Ratio genes

A modulator at 2.00 and one at 2.07 are different sounds, with nothing good between: a ratio searched as a number lands
in narrow holes. A ratio is a gene, one of:

- whole and half multiples from 0.5 to 15 (the YM2612's set);
- a fixed frequency in hertz, for inharmonic sounds and drums;
- measured: a partial of the reference (as `Modal` does today).

Only a detune of a few cents is searched as a number around it.

### The numbers

Each gene brings its numbers with their ranges: a level, envelope times, an edge's index, feedback. They are searched
in the unit cube as today. Where the source gives a number exactly, it is fixed, not searched: an SPC's ADSR converts
to Lunelle's `adsr … fall … steady`, SMPS's rates likewise.

## 3. Searching

Two levels.

**The numbers** of one genome: today's differential evolution, and **CMA-ES** beside it. CMA-ES learns which numbers
move together (an FM index and its operator's level trade against each other), and is usually the stronger for 5 to 50
of them. Both stay seeded and deterministic.

**The structure**: a population of genomes, changed by mutations:

- add or remove an operator; split one into two;
- add, remove or move an edge; change an edge's kind;
- change a kind, a ratio gene or an envelope family; toggle feedback.

As NEAT does for networks, genomes are grouped by how alike they are and compete within their group, so a new
structure isn't beaten by a well-tuned old one before its numbers have been searched.

**The budget** is what makes this affordable: every new genome gets a short fit (few generations, the fast path, a
coarse judge); the best third a longer one; the best of those a full one (successive halving). A mutated genome starts
from its parent's numbers for every gene it kept.

**The Mega Drive's own space** is small enough to search whole: its 8 algorithms, 8 feedback amounts and the ratio
genes of 4 operators. For a Mega Drive target that is the structure search, and the open one is for going past the
chip.

## 4. The style prior

A folder of voices in a style is real sound design in it. From them the fitter
learns how often each algorithm was used, which ratios basses, leads and brass take, how much feedback, how strong the
modulators. Starting populations and mutations are drawn from those, not uniformly, so the search stays where the
console's composers worked, and even its surprises sound of the era. A SNES prior comes from the SPCs the same way:
how long their loops are, how bright, which envelopes.

The prior is a file the fitter writes from a folder of patches (`fit prior <out.json> <patchDir> ...`), so a set of
voices of any style can be one.

## 5. Ways of combining operators

FM with feedback and a mix of heard operators is all the YM2612 has, so for Mega Drive targets it is enough. SNES
samples are any waveform, often recordings (strings, choirs, pianos), and FM reaches some of them only with many
operators or not at all. These would widen what a patch can be, each a change to the synth of its own, in this order:

1. **A harmonic wave**: an operator playing one period built from a list of harmonic levels (and phases) in the patch
   file. A SNES loop *is* one waveform repeating, so this fits one exactly, as numbers, and the fitter's job is then
   its attack and its envelope. It is the most direct of all for SNES voices. Several lists crossfaded over the note
   would make it a wavetable, for tones whose colour moves.
2. **Ring and amplitude modulation**: an edge that multiplies, not one that bends phase. Bells, metal and tremolo
   textures from two operators.
3. **A filter on one operator** (and a formant: a few fixed resonances): voices and brass, whose colour is fixed peaks
   whatever the note, which neither FM nor one filter after the mix makes.
4. **Phase modulation onto saw and pulse**, which `Build` refuses today.
5. **Hard sync**: one operator restarting another each period, for the bright, vocal leads of the era's synths.

The genome treats each as a kind of operator or edge, so adding one widens the search with no change to it.

Beside the patch, the **console's own grit** belongs in output stages, say the Mega Drive's coarse DAC and low-pass:
a SNES stage with the chip's Gaussian interpolation (a soft low-pass at 32 kHz), BRR's 4-bit noise (each sample
re-quantised as the chip's compression would), and its echo with the 8-tap filter. Fitting a clean patch heard through
the stage lets the stage make the grit, which matched noise can't.

The fitter has the first part of the SNES's: `fit sound --stage snes` hears every candidate sampled at the note's rate and
played through the interpolation (`lib/Fit/SnesStage.cs`), as sums over harmonics in the search and as audio for the
finalists. It's an option, since a sample from anywhere else never went through the chip. A SNES sample's own loop, played
through it, comes back as the note the chip made to within 0.01 of the cost, except where the sample plays far above the
chip's rate. The BRR noise, the echo, and a Mega Drive stage aren't built.

## 6. The palette and the ear

**Two axes, not one**: each fit keeps the patches that no other beats on both error and operator count, so it ends with
a choice ("3 operators at this error, 6 at this"), not a patch grown to 16 operators patching small errors.

**The palette** (MAP-Elites): a map whose cells are kinds of difference from the target, say brightness against attack
time against operator count, each holding the best patch found for that cell. It fills as the search runs, and is a set
of voices around the reference, all close, each its own. For a composer after "like it, not it", this is the result.

**The listening page** (as `drums page` today): the reference, then the two-axis choice and the palette, each played
at several notes and through the console's stage. Picks made there are written back, and the next run starts from
them (interactive evolution).

## 7. Commands

One command fits anything, `fit sound <reference> <outDir>`, and `tools/analysis/README.md` has the rest. A voice is fitted
two ways at once, by the search over genomes and as one harmonic wave, and both are judged by the same render through
Lunelle.

**The operators win by default.** A harmonic wave often comes nearer, but its numbers are a list nobody can turn by ear,
and a patch is there to be changed. So the wave is a fallback, chosen only when the best operator patch is further from
the target than it by a fixed penalty (0.75: about 4.5 dB of band error). The small charge for each operator ranks
operator patches among themselves, and never counts for the wave. Where the wave keeps winning, the search is missing a
structure or a waveform.

The fitter knows nothing of any console's file formats: a reference is a WAV, a SoundFont's instrument, or a target file
(`fit-target/1`), which is how a tool that reads something else hands it a voice.

## 8. Order of work

1. **Measures and judges**: ERB bands, attack, the three dimensions, several notes, and the one-period fast path.
   The drum judge kept, and its scores reproduced.
2. **Genomes and CMA-ES**: ratio genes, locks, the drum templates as locked genomes, and `fit megadrive`. With 1, this
   fits SNES loops and most Mega Drive voices.
3. **The style prior** from the converted voices.
4. **The structure search**: mutations, groups, successive halving, warm starts, the two axes.
5. **The palette and the listening page**, with picks written back.
6. **Lunelle's new combinations** (§5), the harmonic wave first (built), each as the fits ask for it.
7. **Later, perhaps**: a network trained on rendered random patches to guess a patch from a sound at once, as seeds
   for the search. Rendering gives it unlimited examples; it is worth its cost only once many sounds are being fitted.

## Open questions

- Where the one-period maths lives: a public part of Lunelle's operators, or a copy in the tools kept equal by a test.
- Whether a SNES output stage is Lunelle's own (a song can name only Lunelle's own effects today).
- How a palette is kept in a project: as a folder of patches, or as one patch with its variations.

## Built so far

In `tools/analysis/fit.cs` and `tools/analysis/lib/`:

- **Measures** (§1): ERB band levels with the masking floor, brightness (the ERB centre), odd harmonics' share, at each
  of the target's notes; the envelope's level over the first second as a check. Not yet: spectral
  flux, the multi-resolution loss.
- **The fast path** (§1), checked against Lunelle by `fit check` (within a decibel a harmonic, feedback included)
  and on every finalist, which is rendered through Lunelle and judged again. A ×0.5 operator doubles the period it
  computes. It drifts from Lunelle where high notes alias (a ×10 carrier at E6).
- **Genomes** (§2): sine, saw and pulse operators, phase-modulation edges, feedback, heard operators, ratio genes, a
  filter over what's heard (low, band or high pass: cutoff, Q and how far it follows the note), locks, the YM2612's
  eight algorithms. A filter counts as an operator does in the charge for complexity. In the fast path it's a gain on
  each harmonic, Lunelle's own response at that frequency. Not yet: strings and tubes, the
  filter's envelope, drive. Not yet: fixed and measured ratios, detune, the drum templates as
  locked genomes.
- **Search** (§3): CMA-ES for the numbers; rounds of successive halving (120, 500, 1600 scorings), survivors kept by
  shape first, children by mutation starting from their parent's numbers. `--open` unlocks the structure. Grouping is
  by shape, not NEAT's distance.
- **The prior** (§4): `fit prior` learns structures, ratios and voices from patch files; the search starts from the
  voices and draws ratios from it.
- **The palette and the page** (§6): every scoring offered to a MAP-Elites map (operator count × brightness ×
  hollowness); the front by operator count; `index.html` with the reference and each finalist at every note, its
  patch, and the middle note's bands drawn. Not yet: picks written back.
- **The harmonic wave** (§5, 1) beside the search, and the choice between them (§7). It's made from the loop's DFT
  (levels and phases, when the loop is whole periods) and from the notes (each harmonic's level against its note's,
  averaged over the notes that reach it), then the notes' cut to fewer harmonics. The notes' version is the nearer
  where a sampler's interpolation dulls the loop. Not yet: a harmonic wave as a genome's operator, under FM or beside
  sines, and a wavetable for tones whose colour moves.
- **What rings** (`ModesFit.cs`), for struck targets in an open fit. Partials are read off each note (frequency, level at
  the strike, seconds to fall 60 dB), grouped over the notes by ratio, and made into banks of 2 to 9 modes, the lowest in
  an operator of its own and the rest in one or several, each with its `keyLevel` and `keyDecay`. A model of the ringing,
  worked out and not rendered, tunes the numbers. Lunelle's envelopes rise in half a millisecond at the least, so the tap
  that drives them gives a mode 12 dB less an octave from about 1 kHz up: the model has it, and the modes' levels make up
  for it. A mode's ratio is the same on every note, where a real bar's overtones drift a little over the keyboard. Not
  yet: modes under or beside searched operators.
- **Moments** (`Moments.cs`): a struck note is judged at four moments, its bands from true frequencies, and a held one whose
  recordings have their attacks at five over its first half second. The search hears them too: one period for each moment,
  with every operator held at the level its envelope has there. So a struck patch costs four tones a note to score, not
  one; operators no feedback reaches are worked out several samples at a time to pay for it.
- **Envelopes** (`Timing.cs`), found with the other numbers: of a struck target a decay for each operator and two
  `keyDecay`s, of a held one an attack for the heard operators and one for the modulators. A child keeps its parent's
  decays by operator. Not yet: an attack each, a held note's fall, and anything under the SNES stage, which has no
  moments.
- **Velocity** (`Dynamics.cs`), where a target has notes at more than one: each note is played at its own, and how far each
  operator and the filter follow it is searched, a number each (Lunelle's `velocity`). What rings, and noise, get theirs
  the same way. Where the recordings kept their levels (loud at least 3 dB over soft), the step from soft to loud is judged
  too, over the pitches together and with 3 dB free. A patch's evenness over the keyboard is among notes played alike. Not
  yet: velocities out of a SoundFont's zones. A patch can't have less of a step than the velocity squared gives it.
- **Noise** (`NoiseFit.cs`, `Breath.cs`), in an open fit, after the search and not in it: noise adds to a tone without
  changing it. From how a patch was heard and what Lunelle's noise is known to give each band, the level, colour, keyLevel
  and a knock's decay are worked out by sums, and then it's heard again. The six nearest patches are tried with it. A held
  note's noise is the middling bin of the gaps between its harmonics, so a vibrato's skirts aren't taken for breath. Not
  yet: noise that follows the note, or modulates it.
- **Targets** (§7): recordings, looped samples, SoundFont instruments and target files. A recording's envelope is drawn
  from its level: a rise, a decay and a slower fall.
- **Drums**: the templates (kick, tom, two snares, timpani, measured modes), their judge and differential evolution,
  under the same command.
