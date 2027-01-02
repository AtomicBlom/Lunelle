using BinaryVibrance.Sirrow.Dsp;

namespace BinaryVibrance.Lunelle.Chip;

/// <summary>Envelopes as patches name them: shorthand for <see cref="EnvelopeShape"/>.</summary>
public static class Env
{
	/// <summary>
	/// An attack, decay (seconds to fall 60 dB toward the sustain), sustain (0 to 1) and release. <paramref name="fall"/>
	/// carries a held note on down from the sustain, 60 dB over so many seconds (0 holds it), as an FM chip's second decay
	/// does; <paramref name="steady"/> makes the decay fall at a steady rate in decibels until it reaches the sustain, as a
	/// chip's does, where by default it eases toward it. <paramref name="delay"/> holds the attack back so many seconds after
	/// the note's start: another player's pluck a moment later, or a breath after a strike. With no sustain it plays even if the
	/// note is let go first.
	/// </summary>
	public static EnvelopeShape Adsr(float attack, float decay, float sustain, float release, float fall = 0f, bool steady = false,
		float delay = 0f) =>
		EnvelopeShape.Adsr(attack, decay, sustain, release, fall, steady, delay);

	/// <summary>Struck: at once to full, then dying 60 dB over <paramref name="seconds"/> whether held or not.</summary>
	public static EnvelopeShape Decay(float seconds) => EnvelopeShape.Struck(seconds);

	/// <summary>On and off, with only enough of a ramp either way not to click.</summary>
	public static EnvelopeShape Gate => EnvelopeShape.Gate;
}
