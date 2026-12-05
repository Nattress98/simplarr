import type { HlsConfig } from 'hls.js'
import type Mpegts from 'mpegts.js'

/**
 * Start four target durations behind the live edge and keep more media
 * buffered so short network stalls do not starve audio playback.
 */
export const HLS_PLAYER_CONFIG: Partial<HlsConfig> = {
  liveSyncDurationCount: 4,
  maxBufferLength: 60,
  maxMaxBufferLength: 120,
}

/**
 * Keep a little more latency in the HTMLMediaElement buffer. Chasing the live
 * edge with the defaults (1.5s / 0.5s) was tight enough to cause audible gaps
 * on jittery provider streams.
 */
export const MPEGTS_PLAYER_CONFIG: Mpegts.Config = {
  enableWorker: true,
  enableStashBuffer: true,
  stashInitialSize: 1024 * 1024,
  fixAudioTimestampGap: true,
  liveBufferLatencyChasing: true,
  liveBufferLatencyMaxLatency: 4,
  liveBufferLatencyMinRemain: 2,
}

const AUDIO_CODEC_NAMES: Record<string, string> = {
  'ac-3': 'Dolby Digital (AC-3)',
  'ec-3': 'Dolby Digital Plus (E-AC-3)',
  ac3: 'Dolby Digital (AC-3)',
  eac3: 'Dolby Digital Plus (E-AC-3)',
  dtsc: 'DTS',
  dtsh: 'DTS-HD',
  dtse: 'DTS Express',
  flac: 'FLAC',
  opus: 'Opus',
}

/**
 * Audio codecs the client-side compatibility layer knows how to decode. Keep
 * this list in sync with the decoders registered in `audioCompat.ts`.
 */
const COMPAT_AUDIO_CODECS = new Set(['ac-3', 'ec-3', 'ac3', 'eac3'])

/** A human-readable name for an audio codec string, e.g. `ec-3`. */
export function audioCodecLabel(codec: string | null | undefined): string {
  const normalized = codec?.trim().toLowerCase()
  if (!normalized) return 'unknown audio'
  return AUDIO_CODEC_NAMES[normalized] ?? normalized.toUpperCase()
}

/**
 * Whether the client-side audio compatibility layer can decode this codec.
 * This must stay cheap: it is called from the native playback path.
 */
export function isCompatAudioCodec(codec: string | null | undefined): boolean {
  const normalized = codec?.trim().toLowerCase()
  return !!normalized && COMPAT_AUDIO_CODECS.has(normalized)
}

/**
 * Feature-detect the pieces the compatibility layer needs. The layer still
 * guards every step separately; this is only a cheap pre-flight check so we
 * do not destroy working native playback for a pipeline that cannot run.
 */
export function canUseAudioCompat(): boolean {
  try {
    const mediaSource = typeof MediaSource !== 'undefined'
      ? MediaSource
      : (window as unknown as { ManagedMediaSource?: typeof MediaSource }).ManagedMediaSource
    return !!mediaSource
      && typeof ReadableStream !== 'undefined'
      && typeof WritableStream !== 'undefined'
      && typeof fetch === 'function'
      && typeof Worker !== 'undefined'
  } catch {
    return false
  }
}

/**
 * The compatibility layer is enabled by default. It can be turned off at build
 * time with `VITE_AUDIO_COMPAT=off`, or at runtime for one browser with
 * `localStorage.setItem('signal:audio-compat', 'off')`.
 */
export function audioCompatEnabled(): boolean {
  if (import.meta.env.VITE_AUDIO_COMPAT === 'off') return false
  try {
    return window.localStorage.getItem('signal:audio-compat') !== 'off'
  } catch {
    return true
  }
}

const isMseAudioCodecSupported = (codec: string) =>
  typeof MediaSource !== 'undefined' && MediaSource.isTypeSupported(`audio/mp4; codecs="${codec}"`)

/**
 * Returns an explanation when the browser cannot decode the stream's audio
 * track. Audio codecs such as E-AC-3 and AC-3 are common on UHD feeds but are
 * not supported by most Chromium MSE implementations, so the video plays with
 * no sound while mpegts.js/hls.js silently drop the audio track.
 */
export function unsupportedAudioMessage(
  codec: string | null | undefined,
  isSupported: (codec: string) => boolean = isMseAudioCodecSupported,
): string | null {
  const normalized = codec?.trim().toLowerCase()
  if (!normalized || isSupported(normalized)) return null
  const label = audioCodecLabel(normalized)
  return `This channel uses ${label} audio, which this browser cannot decode, so sound will be missing. Try a different quality of this channel, or play it in a browser with ${label} support (for example Microsoft Edge on Windows or Safari on macOS).`
}
