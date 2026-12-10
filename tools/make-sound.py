"""Generates the soft "volume set" sound (src/VolumeLeveler.App/Assets/volume-soft.wav).

The sounds are synthesized here from plain sine waves, so they are original work of this project and
carry no third-party license.
Run: py -I tools/make-sound.py soft src/VolumeLeveler.App/Assets/volume-soft.wav   (the shipped sound is "soft";
the other variants were the candidates the user listened to)
"""
import math
import struct
import sys
import wave

RATE = 44100
PEAK = 0.28  # about -11 dBFS: quieter than the Windows "Default Beep"


def note(t, freq, partials, vibrato_hz=0.0, vibrato_cents=0.0, detune_cents=0.0):
    """A soft tone: partials = [(ratio, amplitude, decay seconds)]. A slow vibrato and a second, slightly
    detuned voice (a gentle beat, like two strings) give the light modulation."""
    bend = 2 ** (vibrato_cents * math.sin(2 * math.pi * vibrato_hz * t) / 1200) if vibrato_hz else 1.0
    out = 0.0
    for ratio, amp, tau in partials:
        env = amp * math.exp(-t / tau)
        f = freq * ratio * bend
        out += env * math.sin(2 * math.pi * f * t)
        if detune_cents:
            out += env * 0.6 * math.sin(2 * math.pi * f * 2 ** (detune_cents / 1200) * t)
    return out


def tok(t):  # 1.2 first draft: short wooden "tok"
    return note(t, 659.25, [(1.0, 1.0, 0.085), (2.0, 0.18, 0.04), (3.0, 0.05, 0.022), (0.5, 0.1, 0.07)])


def bell(t):  # soft bell, one note, slow vibrato and a gentle beat
    return note(t, 659.25, [(1.0, 1.0, 0.42), (2.0, 0.22, 0.18), (2.76, 0.06, 0.09), (0.5, 0.12, 0.35)],
                vibrato_hz=4.5, vibrato_cents=6, detune_cents=4)


def chime(t):  # two notes a major third apart (C5, E5), the second a little later
    first = note(t, 523.25, [(1.0, 1.0, 0.35), (2.0, 0.15, 0.15), (0.5, 0.1, 0.3)], 4.0, 5, 3)
    t2 = t - 0.11
    second = note(t2, 659.25, [(1.0, 0.9, 0.45), (2.0, 0.15, 0.18), (0.5, 0.08, 0.35)], 4.0, 5, 3) if t2 > 0 else 0.0
    if 0 < t2 < 0.012:
        second *= 0.5 - 0.5 * math.cos(math.pi * t2 / 0.012)
    return first + second


def glow(t):  # warm, lower, swells in softly: more "pad" than bell
    swell = 1 - math.exp(-t / 0.035)
    return swell * note(t, 440.0, [(1.0, 1.0, 0.5), (2.0, 0.3, 0.25), (3.0, 0.08, 0.12), (0.5, 0.15, 0.45)],
                        vibrato_hz=3.5, vibrato_cents=8, detune_cents=5)


def plain(freq, tau, harmonic=0.08, tremolo=0.0):
    """A plain, rounded tone: one sine, a whisper of the octave, a slow fade; optional gentle tremolo."""
    def fn(t):
        swell = 1 - math.exp(-t / 0.02)
        trem = 1 - tremolo * (0.5 - 0.5 * math.cos(2 * math.pi * 3.0 * t))
        return swell * trem * note(t, freq, [(1.0, 1.0, tau), (2.0, harmonic, tau / 3)])
    return fn


VARIANTS = {
    "tok": (tok, 0.26), "bell": (bell, 0.75), "chime": (chime, 0.8), "glow": (glow, 0.8),
    "soft": (plain(440.0, 0.16), 0.5),            # A4, plain
    "warm": (plain(392.0, 0.20, 0.12), 0.55),     # G4, a little lower and rounder
    "felt": (plain(587.33, 0.13, 0.18), 0.45),    # D5, like a muted piano key
    "breath": (plain(523.25, 0.22, 0.06, 0.12), 0.6),  # C5, very light tremolo
}
ATTACK_S = 0.010  # raised-cosine fade-in: no click at the start
FADE_OUT_S = 0.08


def render(fn, length):
    count = int(RATE * length)
    raw = []
    for i in range(count):
        t = i / RATE
        v = fn(t)
        if t < ATTACK_S:
            v *= 0.5 - 0.5 * math.cos(math.pi * t / ATTACK_S)
        if length - t < FADE_OUT_S:
            v *= max(0.0, (length - t) / FADE_OUT_S)
        raw.append(v)
    scale = PEAK / max(abs(v) for v in raw)
    return b"".join(struct.pack("<h", int(round(v * scale * 32767))) for v in raw)


def main(variant, path):
    fn, length = VARIANTS[variant]
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(render(fn, length))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "soft", sys.argv[2] if len(sys.argv) > 2 else "volume-soft.wav")
