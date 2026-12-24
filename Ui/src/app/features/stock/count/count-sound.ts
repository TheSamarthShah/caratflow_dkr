import { Injectable, signal } from '@angular/core';

const KEY = 'cf.count.sound';

/**
 * Two tones, so that nobody has to look at the screen for every piece: one short high tone for "found", two low ones for
 * anything else. Made by the browser (Web Audio: an oscillator is a tone generator), so there are no sound files to load.
 * On or off is remembered per PC, not per person: it depends on the room.
 */
@Injectable({ providedIn: 'root' })
export class CountSound {
  readonly on = signal(this.stored());
  private audio: AudioContext | null = null;

  toggle(): void {
    this.on.update((on) => !on);
    try { localStorage.setItem(KEY, this.on() ? 'on' : 'off'); } catch { /* remembered until the page closes */ }
    if (this.on()) this.found();
  }

  found(): void {
    this.tone(1300, 0, 0.07);
  }

  problem(): void {
    this.tone(240, 0, 0.16);
    this.tone(240, 0.22, 0.16);
  }

  private tone(hertz: number, after: number, seconds: number): void {
    if (!this.on() || typeof AudioContext === 'undefined') return;
    try {
      this.audio ??= new AudioContext();
      // Browsers start audio "suspended" until the page has had a key press; a scan is one.
      if (this.audio.state === 'suspended') void this.audio.resume();
      const at = this.audio.currentTime + after;
      const wave = this.audio.createOscillator();
      const volume = this.audio.createGain();
      wave.frequency.value = hertz;
      volume.gain.setValueAtTime(0.25, at);
      volume.gain.exponentialRampToValueAtTime(0.001, at + seconds); // fades out: no click at the end
      wave.connect(volume).connect(this.audio.destination);
      wave.start(at);
      wave.stop(at + seconds);
    } catch { /* no sound device: the screen still says it */ }
  }

  private stored(): boolean {
    try { return localStorage.getItem(KEY) !== 'off'; } catch { return true; }
  }
}
