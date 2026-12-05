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
  dtsc: 'DTS',
  dtsh: 'DTS-HD',
  dtse: 'DTS Express',
  flac: 'FLAC',
  opus: 'Opus',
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
  const label = AUDIO_CODEC_NAMES[normalized] ?? normalized.toUpperCase()
  return `This channel uses ${label} audio, which this browser cannot decode, so sound will be missing. Try a different quality of this channel, or play it in a browser with ${label} support (for example Microsoft Edge on Windows or Safari on macOS).`
}
