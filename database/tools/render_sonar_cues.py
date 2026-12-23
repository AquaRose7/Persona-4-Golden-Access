# Renders the sounds Arcana makes itself to WAV files in database/sounds: the sonar's door, person and shop, and the
# signals (ambush, layer, reach, spotted, lost) and the Shadow's held drone (2026-12-21: P4G uses all of Arcana's sounds).
# Ported from Arcana's src/core/sonar_cues.cpp (Copyright (c) 2026 ChipsAhoiMcCoy, zlib; see LICENSES/arcana-zlib.txt).
# Altered: Python, writes 16-bit WAVs. This is not the original software.
#
# The other sonar sounds (exit, object, event, fragment, stairs, shadow, the route pings) are files Arcana ships,
# copied byte for byte (Grim Dark's sounds by Austin Hicks, zlib; the stairs from Kenney's CC0 pack).
#
# Usage: py database/tools/render_sonar_cues.py   (no third-party modules needed)
import math
import os
import struct
import wave

RATE = 44100
PI = math.pi
CUE_LOUDNESS = 0.13   # Arcana's kCueLoudness: every cue at one K-weighted loudness
CUE_PEAK = 0.9


class Noise:
    def __init__(self, seed):
        self.s = seed & 0xFFFFFFFF

    def next(self):
        self.s = (self.s * 1664525 + 1013904223) & 0xFFFFFFFF
        return ((self.s >> 8) & 0xFFFF) / 32767.5 - 1.0


class BandPass:
    """Two-pole band-pass (RBJ, constant peak gain); the centre may move per sample."""
    def __init__(self):
        self.x1 = self.x2 = self.y1 = self.y2 = 0.0

    def run(self, x, hz, q, rate):
        w = 2.0 * PI * hz / rate
        alpha = math.sin(w) / (2.0 * q)
        a0 = 1.0 + alpha
        y = (alpha * x - alpha * self.x2 + 2.0 * math.cos(w) * self.y1 - (1.0 - alpha) * self.y2) / a0
        self.x2, self.x1, self.y2, self.y1 = self.x1, x, self.y1, y
        return y


class LowPass:
    def __init__(self):
        self.y = 0.0

    def run(self, x, hz, rate):
        self.y += (1.0 - math.exp(-2.0 * PI * hz / rate)) * (x - self.y)
        return self.y


class Biquad:
    def __init__(self, b0, b1, b2, a1, a2):
        self.b0, self.b1, self.b2, self.a1, self.a2 = b0, b1, b2, a1, a2
        self.x1 = self.x2 = self.y1 = self.y2 = 0.0

    def run(self, x):
        y = self.b0 * x + self.b1 * self.x1 + self.b2 * self.x2 - self.a1 * self.y1 - self.a2 * self.y2
        self.x2, self.x1, self.y2, self.y1 = self.x1, x, self.y1, y
        return y


def frames(seconds):
    return int(round(RATE * seconds))


def ease(t):
    t = min(max(t, 0.0), 1.0)
    return t * t * (3.0 - 2.0 * t)


def env_ad(sec, attack, tau):
    rise = 0.5 - 0.5 * math.cos(PI * sec / attack) if sec < attack else 1.0
    return rise * math.exp(-max(0.0, sec - attack) / tau)


def env_note(sec, length, attack, release):
    rise = 0.5 - 0.5 * math.cos(PI * sec / attack) if sec < attack else 1.0
    left = length - sec
    fall = 0.5 - 0.5 * math.cos(PI * max(0.0, left) / release) if left < release else 1.0
    return rise * fall


# ---- the three sounds ----

def door_cue():
    """One hollow knock on a wooden door: five damped panel modes and the knuckle's tap."""
    n = frames(0.12)
    modes = [(185.0, 0.050, 1.0), (410.0, 0.032, 0.65), (735.0, 0.020, 0.40), (1190.0, 0.012, 0.28), (2040.0, 0.006, 0.18)]
    noise, tap = Noise(0x1234ABCD), BandPass()
    v = []
    for i in range(n):
        sec = i / RATE
        s = sum(amp * math.sin(2.0 * PI * hz * sec) * math.exp(-sec / tau) for hz, tau, amp in modes)
        s += tap.run(noise.next(), 2400.0, 0.9, RATE) * 1.4 * math.exp(-sec / 0.003)
        v.append(s * (1.0 - math.exp(-sec / 0.0007)))
    return v


def person_cue():
    """A whistled "yoo-hoo" in one breath: scoops up into E6 and falls a minor third."""
    length = 0.15
    n = frames(length)
    noise, breath = Noise(0x6A09E667), BandPass()
    phase = 0.0
    v = []
    for i in range(n):
        sec, t = i / RATE, i / n
        fall = (1109.0 / 1319.0) ** ease((t - 0.35) / 0.45)
        scoop = 1.0 - 0.05 * math.exp(-sec / 0.012)
        hz = 1319.0 * fall * scoop * (1.0 + 0.005 * math.sin(2.0 * PI * 5.5 * sec))
        phase += 2.0 * PI * hz / RATE
        env = env_note(sec, length, 0.014, length * 0.35)
        tone = math.sin(phase) + 0.06 * math.sin(2.0 * phase)
        air = 0.9 + 1.2 * math.exp(-sec / 0.02)
        v.append(tone * env + breath.run(noise.next(), hz, 7.0, RATE) * air * env)
    return v


def strike(v, hz, level, ring, seed):
    parts = [(1.0, 0.130, 1.0), (2.0, 0.085, 0.30), (2.76, 0.060, 0.45), (4.07, 0.035, 0.22), (5.40, 0.020, 0.12)]
    noise, soft = Noise(seed), LowPass()
    for i in range(len(v)):
        sec = i / RATE
        s = 0.0
        for ratio, tau, amp in parts:
            if hz * ratio < RATE * 0.45:
                s += amp * math.sin(2.0 * PI * hz * ratio * sec) * math.exp(-sec / (tau * ring))
        s += soft.run(noise.next(), 5000.0, RATE) * 0.5 * math.exp(-sec / 0.0015)
        v[i] += s * (1.0 - math.exp(-sec / 0.0008)) * level


def shop_cue():
    """A till's "ching": two small bells a fifth apart (C6, G6) struck together."""
    v = [0.0] * frames(0.15)
    strike(v, 1047.0, 1.0, 1.0, 0x0BADF00D)
    strike(v, 1568.0, 0.6, 1.0, 0x5EED1234)
    return v


# ---- the signals ----

def glass(v, at, hz, hz_to, tau, level):
    """One glassy tick into v at `at` s, its pitch flicking from hz to hz_to over its first 20 ms."""
    start, phase = frames(at), 0.0
    for i in range(len(v) - start):
        sec = i / RATE
        phase += 2.0 * PI * hz * (hz_to / hz) ** ease(sec / 0.02) / RATE
        s = math.sin(phase) + 0.35 * math.sin(2.41 * phase) * math.exp(-sec / (tau * 0.5))
        v[start + i] += s * env_ad(sec, 0.0008, tau) * level


def ambush_cue():
    """The strike will land from behind: one glassy tick that flicks up a fifth."""
    v = [0.0] * frames(0.11)
    glass(v, 0.0, 1760.0, 2637.0, 0.035, 1.0)
    return v


def layer_cue():
    """The controller's mod layer opened: one soft, low glass tick."""
    v = [0.0] * frames(0.08)
    glass(v, 0.0, 1245.0, 1245.0, 0.022, 1.0)
    return v


def reach_cue():
    """A blade drawn: a hiss sweeping up, then a quick bright steel ting."""
    n = frames(0.10)
    noise, hiss = Noise(0x3C6EF372), BandPass()
    v = []
    for i in range(n):
        sec = i / RATE
        sweep = 2000.0 + 4000.0 * min(1.0, sec / 0.015)
        ring = (math.sin(2.0 * PI * 1976.0 * sec) + 0.8 * math.sin(2.0 * PI * 1990.0 * sec)
                + 0.45 * math.sin(2.0 * PI * 3140.0 * sec) * math.exp(-sec / 0.02)
                + 0.25 * math.sin(2.0 * PI * 4730.0 * sec) * math.exp(-sec / 0.012))
        v.append(hiss.run(noise.next(), sweep, 2.5, RATE) * 1.8 * env_ad(sec, 0.002, 0.008)
                 + ring * 0.5 * env_ad(sec, 0.003, 0.032))
    return v


def spotted_cue():
    """An alarm: one buzzing note jumping up a tritone, E flat 5 to A5."""
    length = 0.14
    n = frames(length)
    phase, v = 0.0, []
    for i in range(n):
        sec = i / RATE
        hz = 622.0 * (880.0 / 622.0) ** ease((sec - 0.035) / 0.012)
        phase += 2.0 * PI * hz / RATE
        s, k = 0.0, 1
        while k * hz < 7000.0:
            s += math.sin(k * phase) / k * math.exp(-k * hz / 2500.0)
            k += 1
        v.append(s * env_note(sec, length, 0.004, 0.04))
    return v


def lost_cue():
    """It has lost you again: one soft round note sinking a fourth, D5 to A4."""
    n = frames(0.16)
    phase, v = 0.0, []
    for i in range(n):
        sec = i / RATE
        hz = 587.0 * (440.0 / 587.0) ** ease((sec - 0.03) / 0.07)
        phase += 2.0 * PI * hz / RATE
        s = math.sin(phase) + 0.18 * math.sin(2.0 * phase) + 0.05 * math.sin(3.0 * phase)
        v.append(s * env_ad(sec, 0.012, 0.07))
    return v


def drone_loop():
    """The Shadow's held sound: a buzzing 73 Hz tone rasping 17 times a second under a breath of noise; loops seamlessly."""
    n, fade = frames(1.0), frames(0.05)
    tone = []
    for i in range(n):
        t = i / RATE
        s, k = 0.0, 1
        while k * 73.0 < 6000.0:
            s += math.sin(2.0 * PI * k * 73.0 * t) / k
            k += 1
        rasp = 1.0 - 0.45 * (0.5 + 0.5 * math.sin(2.0 * PI * 17.0 * t))
        tone.append(0.35 * s * rasp)
    noise, band = Noise(0x9E3779B9), BandPass()
    breath = [band.run(noise.next(), 2500.0, 0.9, RATE) for _ in range(n + fade)]
    v = []
    for i in range(n):
        b = breath[i]
        if i < fade:
            w = i / fade
            b = breath[i] * w + breath[n + i] * (1.0 - w)
        v.append(tone[i] + 0.6 * b)
    mean = sum(v) / n
    v = [s - mean for s in v]
    rms = math.sqrt(sum(s * s for s in v) / n)
    peak = max(abs(s) for s in v)
    g = CUE_LOUDNESS / rms if rms > 1e-9 else 1.0
    if peak * g > CUE_PEAK:
        g = CUE_PEAK / peak
    return [s * g for s in v]


# ---- finishing: no DC, a small room, soft ends, the common loudness ----

def room(v, mix):
    comb_ms, diff_ms = [11.3, 13.7, 15.9, 17.9], [4.9, 1.7]
    combs = [{"buf": [0.0] * max(1, frames(ms / 1000.0)), "at": 0, "lp": 0.0} for ms in comb_ms]
    diffs = [{"buf": [0.0] * max(1, frames(ms / 1000.0)), "at": 0} for ms in diff_ms]
    feedback, damp, g = 0.45, 0.35, 0.6
    for idx, s in enumerate(v):
        wet = 0.0
        for c in combs:
            out = c["buf"][c["at"]]
            c["lp"] = out * (1.0 - damp) + c["lp"] * damp
            c["buf"][c["at"]] = s + c["lp"] * feedback
            c["at"] = (c["at"] + 1) % len(c["buf"])
            wet += out
        wet *= 0.25
        for d in diffs:
            dv = d["buf"][d["at"]]
            inp = wet + dv * g
            d["buf"][d["at"]] = inp
            d["at"] = (d["at"] + 1) % len(d["buf"])
            wet = dv - inp * g
        v[idx] = s + wet * mix


def k_weighted(v):
    f0, gain_db, q = 1681.974450955533, 3.999843853973347, 0.7071752369554196
    k = math.tan(PI * f0 / RATE)
    vh = 10.0 ** (gain_db / 20.0)
    vb = vh ** 0.4996667741545416
    a0 = 1.0 + k / q + k * k
    shelf = Biquad((vh + vb * k / q + k * k) / a0, 2.0 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0,
                   2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0)
    f0, q = 38.13547087602444, 0.5003270373238773
    k = math.tan(PI * f0 / RATE)
    a0 = 1.0 + k / q + k * k
    high = Biquad(1.0, -2.0, 1.0, 2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0)
    return [high.run(shelf.run(x)) for x in v]


def cue_loudness(v):
    k = k_weighted(v)
    win, step = max(1, frames(0.1)), max(1, frames(0.002))
    sq = [0.0]
    for x in k:
        sq.append(sq[-1] + x * x)
    best = 0.0
    for at in range(0, len(k), step):
        end = min(len(k), at + win)
        best = max(best, (sq[end] - sq[at]) / win)
    return math.sqrt(best)


def finish(v, room_mix=0.14):
    mean = sum(v) / len(v)
    v[:] = [s - mean for s in v]
    if room_mix > 0:
        room(v, room_mix)
    n = len(v)
    fin, fout = min(n // 2, frames(0.002)), min(n // 2, frames(0.018))
    for i in range(fin):
        v[i] *= 0.5 - 0.5 * math.cos(PI * i / fin)
    for i in range(fout):
        v[n - 1 - i] *= 0.5 - 0.5 * math.cos(PI * i / fout)
    peak = max(abs(s) for s in v)
    now = cue_loudness(v)
    if now <= 1e-9 or peak <= 1e-9:
        return v
    g = CUE_LOUDNESS / now
    if peak * g > CUE_PEAK:
        g = CUE_PEAK / peak
    return [s * g for s in v]


def write_wav(path, v):
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(b"".join(struct.pack("<h", int(max(-1.0, min(1.0, s)) * 32767)) for s in v))


def main():
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "sounds")
    for name, make in (("door", door_cue), ("person", person_cue), ("shop", shop_cue)):
        path = os.path.normpath(os.path.join(out, f"sonar_{name}.wav"))
        write_wav(path, finish(make()))
        print("wrote", path)
    for name, make in (("ambush", ambush_cue), ("layer", layer_cue), ("reach", reach_cue), ("spotted", spotted_cue),
                       ("lost", lost_cue)):
        path = os.path.normpath(os.path.join(out, f"signal_{name}.wav"))
        write_wav(path, finish(make(), 0.12))
        print("wrote", path)
    path = os.path.normpath(os.path.join(out, "shadow_drone.wav"))
    write_wav(path, drone_loop())   # its own loudness, measured over the loop (no fades: they'd break the seam)
    print("wrote", path)


if __name__ == "__main__":
    main()
