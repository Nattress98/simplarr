import {
  Conversion,
  HLS_FORMATS,
  Input,
  MPEG_TS,
  Mp4OutputFormat,
  Output,
  ReadableStreamSource,
  StreamTarget,
  UrlSource,
  AudioSampleSource,
  EncodedVideoPacketSource,
  VideoSampleSource,
  canEncodeAudio,
  type StreamTargetChunk,
} from 'mediabunny'
import { audioCodecLabel, isCompatAudioCodec } from './playerSupport'

/**
 * Client-side audio compatibility layer.
 *
 * Some live channels carry AC-3 or E-AC-3 audio, which most browsers cannot
 * decode. Instead of proxying or transcoding on the server, this module:
 *
 *   1. reads the provider stream directly in the browser,
 *   2. copies the existing video packets unchanged,
 *   3. decodes the AC-3/E-AC-3 audio with a WASM decoder and re-encodes it as
 *      AAC (or Opus when AAC is unavailable),
 *   4. muxes both tracks into fragmented MP4 and feeds that to MSE.
 *
 * The module deliberately knows nothing about React or the rest of the player
 * UI. The player only sees a small status stream and a `stop()` handle.
 */

export type AudioCompatPhase = 'preparing' | 'buffering' | 'playing' | 'failed'

export type AudioCompatStatus = {
  phase: AudioCompatPhase
  /** Codec as reported by the provider, e.g. `ec-3`. */
  sourceCodec: string | null
  /** Codec the layer is producing, e.g. `AAC`. Empty until chosen. */
  targetCodec: string
  /** Seconds of converted media buffered ahead of the playhead. */
  bufferedAhead: number
  /** Optional human-readable detail for failures. */
  detail?: string
}

export type AudioCompatSession = {
  /** Resolves when the converted live stream ends; rejects on a fatal error. */
  done: Promise<void>
  /** Cancels conversion and detaches the media source. Safe to call twice. */
  stop: () => void
}

export type AudioCompatOptions = {
  video: HTMLVideoElement
  url: string
  /** Set when `url` points at an HLS playlist instead of a raw MPEG-TS stream. */
  hls?: boolean
  /** Audio codec reported by the native player, used for status messages. */
  sourceCodec?: string | null
  onStatus?: (status: AudioCompatStatus) => void
  /** Called for problems after conversion has started. */
  onError?: (error: Error) => void
  signal?: AbortSignal
}

type AudioTarget = {
  codec: 'aac' | 'opus'
  codecString: string
  label: string
}

const AAC_TARGET: AudioTarget = { codec: 'aac', codecString: 'mp4a.40.2', label: 'AAC' }
const OPUS_TARGET: AudioTarget = { codec: 'opus', codecString: 'opus', label: 'Opus' }

const MAX_BUFFER_AHEAD = 20
const TRIM_KEEP_BEHIND = 15
const TRIM_INTERVAL_MS = 10_000
const STARTUP_TIMEOUT_MS = 25_000
const STATUS_INTERVAL_MS = 2_000
const STREAM_FETCH_ATTEMPTS = 3
const FRAGMENT_FLUSH_TICK_MS = 500
/**
 * Live conversion briefly runs behind playback (provider jitter, WASM encoder
 * warm-up). Starting with a cushion avoids the start/stop stutter that makes
 * the first minute feel choppy.
 */
const STARTUP_BUFFER_TARGET = 5
/** Never make the user wait longer than this for the cushion. */
const STARTUP_GRACE_MS = 8_000
const MIN_STARTUP_BUFFER = 1
/** Flush more eagerly before playback starts so the first frame appears fast. */
const FRAGMENT_FLUSH_STARTUP_MS = 600
/** ...then let the muxer keep its natural, keyframe-aligned fragment cadence. */
const FRAGMENT_FLUSH_PLAYING_MS = 1_500

let codersReady: Promise<void> | undefined

function ensureCoders(): Promise<void> {
  codersReady ??= (async () => {
    const [ac3, aac] = await Promise.all([
      import('@mediabunny/ac3'),
      import('@mediabunny/aac-encoder'),
    ])
    ac3.registerAc3Decoder()
    aac.registerAacEncoder()
  })().catch((error) => {
    codersReady = undefined
    throw error
  })
  return codersReady
}

function mseConstructor(): typeof MediaSource | null {
  if (typeof MediaSource !== 'undefined') return MediaSource
  return (window as unknown as { ManagedMediaSource?: typeof MediaSource }).ManagedMediaSource ?? null
}

function toError(error: unknown): Error {
  return error instanceof Error ? error : new Error(String(error))
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => window.setTimeout(resolve, ms))
}

function isQuotaError(error: unknown): boolean {
  return error instanceof DOMException && (error.name === 'QuotaExceededError' || error.code === 22)
}

async function fetchLiveStream(url: string, signal: AbortSignal): Promise<Response> {
  let lastResponse: Response | null = null
  for (let attempt = 0; attempt < STREAM_FETCH_ATTEMPTS; attempt++) {
    const response = await fetch(url, {
      signal,
      cache: 'no-store',
      headers: { Accept: '*/*' },
    })
    if (response.ok && response.body) return response
    lastResponse = response
    // Opening the compatibility stream is a second request to the provider.
    // Some providers need a moment to release the slot used by the native
    // player, so retry transient rejections with a growing delay.
    if (attempt + 1 < STREAM_FETCH_ATTEMPTS) {
      await response.body?.cancel().catch(() => undefined)
      if (response.status === 403 || response.status === 409 || response.status === 429 || response.status >= 500) {
        await sleep(900 * (attempt + 1))
        continue
      }
    }
    break
  }
  if (lastResponse?.body) await lastResponse.body.cancel().catch(() => undefined)
  throw new Error(`The provider rejected the compatibility stream${lastResponse ? ` (${lastResponse.status})` : ''}.`)
}

/**
 * HEVC has two equivalent codec-string spellings. MPEG-TS demuxers report
 * `hev1` (parameter sets in-band) while the MP4 muxer writes an `hvc1` sample
 * entry (parameter sets in `hvcC`). Browsers commonly accept only one of the
 * two, so test both before declaring the video unsupported.
 */
function hevcSpellings(codecString: string): string[] {
  const match = /^(hvc1|hev1)\./i.exec(codecString)
  if (!match) return [codecString]
  const alternate = match[1].toLowerCase() === 'hvc1' ? 'hev1' : 'hvc1'
  return [codecString, alternate + codecString.slice(match[1].length)]
}

function supportsVideoInMp4(mediaSource: typeof MediaSource, codecString: string): boolean {
  return hevcSpellings(codecString)
    .some((codec) => mediaSource.isTypeSupported(`video/mp4; codecs="${codec}"`))
}

/**
 * The muxer always writes `hvc1` for HEVC, so advertise that in the
 * SourceBuffer MIME type even when the demuxer reported `hev1`. Chrome rejects
 * `hev1` in MSE outright and would otherwise refuse a stream it can decode.
 */
function sourceBufferMimeType(mediaSource: typeof MediaSource, mimeType: string): string {
  if (!/hev1\./i.test(mimeType)) return mimeType
  const normalized = mimeType.replace(/hev1\./gi, 'hvc1.')
  return mediaSource.isTypeSupported(normalized) ? normalized : mimeType
}

async function chooseAudioTarget(mediaSource: typeof MediaSource): Promise<AudioTarget> {
  // AAC in MP4 is the safest target: every MSE implementation supports it.
  // Opus is the fallback when a build has no AAC encoder available.
  for (const target of [AAC_TARGET, OPUS_TARGET]) {
    if (!mediaSource.isTypeSupported(`audio/mp4; codecs="${target.codecString}"`)) continue
    if (await canEncodeAudio(target.codec, { numberOfChannels: 2, sampleRate: 48_000 })) {
      return target
    }
  }
  throw new Error('This browser has no AAC or Opus encoder available for the compatibility audio track.')
}

function waitForSourceOpen(mediaSource: MediaSource, signal: AbortSignal): Promise<void> {
  if (mediaSource.readyState === 'open') return Promise.resolve()
  return new Promise((resolve, reject) => {
    const onOpen = () => {
      cleanup()
      resolve()
    }
    const onAbort = () => {
      cleanup()
      reject(new DOMException('Aborted', 'AbortError'))
    }
    const cleanup = () => {
      mediaSource.removeEventListener('sourceopen', onOpen)
      signal.removeEventListener('abort', onAbort)
    }
    mediaSource.addEventListener('sourceopen', onOpen, { once: true })
    signal.addEventListener('abort', onAbort, { once: true })
  })
}

function forceOutputFragment(output: Output): Promise<void> {
  if (!('_muxer' in output)) {
    throw new Error('The MP4 output cannot flush live fragments.')
  }

  const muxer = output._muxer
  if (
    !muxer
    || typeof muxer !== 'object'
    || !('forceFragmentFinalization' in muxer)
    || typeof muxer.forceFragmentFinalization !== 'function'
  ) {
    throw new Error('The MP4 output cannot flush live fragments.')
  }

  return Promise.resolve(muxer.forceFragmentFinalization.call(muxer))
}

/**
 * Starts the compatibility pipeline and resolves once the first converted
 * media has been buffered. Startup failures reject so the caller can return to
 * native playback; failures after startup go to `onError`.
 */
export async function startAudioCompat(options: AudioCompatOptions): Promise<AudioCompatSession> {
  const mediaSourceCtor = mseConstructor()
  if (!mediaSourceCtor) throw new Error('Media Source Extensions are not available in this browser.')
  if (!options.url) throw new Error('The stream URL is missing.')

  await ensureCoders()

  const { video } = options
  const executor = new AbortController()

  let stopped = false
  let input: Input | undefined
  let conversion: Conversion | undefined
  let mediaSource: MediaSource | undefined
  let sourceBuffer: SourceBuffer | undefined
  let objectUrl = ''
  let statusTimer: number | undefined
  let fragmentFlushTimer: number | undefined
  let fragmentFlushInFlight = false
  let target: AudioTarget | undefined
  let sourceCodec: string | null = options.sourceCodec ?? null
  let bufferedAhead = 0
  let lastTrimAt = 0
  let lastChunkAt = 0
  let lastForcedFlushAt = 0
  let firstDataSettled = false
  const startupDeadlineAt = performance.now() + STARTUP_GRACE_MS
  let hasSubmittedVideoSample = false
  let hasSubmittedAudioSample = false

  let resolveFirstData: () => void = () => undefined
  let rejectFirstData: (error: unknown) => void = () => undefined
  const firstData = new Promise<void>((resolve, reject) => {
    resolveFirstData = resolve
    rejectFirstData = reject
  })
  void firstData.catch(() => undefined)

  let resolveDone: () => void = () => undefined
  let rejectDone: (error: unknown) => void = () => undefined
  const done = new Promise<void>((resolve, reject) => {
    resolveDone = resolve
    rejectDone = reject
  })
  // The caller may only observe `done` when it tears the player down, so keep
  // an internal handler attached to avoid an unhandled rejection in the
  // meantime. Errors still surface through `onError` and the returned promise.
  void done.catch(() => undefined)

  const publish = (phase: AudioCompatPhase, detail?: string) => {
    options.onStatus?.({
      phase,
      sourceCodec,
      targetCodec: target?.label ?? '',
      bufferedAhead,
      detail,
    })
  }

  const updateBufferedAhead = () => {
    const ranges = video.buffered
    bufferedAhead = ranges.length ? Math.max(0, ranges.end(ranges.length - 1) - video.currentTime) : 0
  }

  /**
   * Start playback only once there is enough converted media to survive a
   * short provider hiccup. If the cushion never fills, begin with what we have
   * after a grace period instead of leaving the player on a black screen.
   */
  const maybeStartPlayback = () => {
    if (firstDataSettled || stopped) return
    if (bufferedAhead < MIN_STARTUP_BUFFER) return
    if (bufferedAhead < STARTUP_BUFFER_TARGET && performance.now() < startupDeadlineAt) return
    firstDataSettled = true
    resolveFirstData()
    void video.play().catch(() => undefined)
  }

  const detachVideo = () => {
    if (video.srcObject instanceof mediaSourceCtor) {
      try { video.srcObject = null } catch { /* ignore */ }
    }
    if (objectUrl && video.src === objectUrl) {
      video.removeAttribute('src')
      video.load()
    }
    if (objectUrl) {
      URL.revokeObjectURL(objectUrl)
      objectUrl = ''
    }
  }

  let abortListener: (() => void) | undefined

  const stop = () => {
    if (stopped) return
    stopped = true
    window.clearInterval(statusTimer)
    window.clearInterval(fragmentFlushTimer)
    if (abortListener) {
      options.signal?.removeEventListener('abort', abortListener)
      abortListener = undefined
    }
    executor.abort()
    void conversion?.cancel().catch(() => undefined)
    try { input?.dispose() } catch { /* ignore */ }
    detachVideo()
    if (!firstDataSettled) {
      firstDataSettled = true
      rejectFirstData(new DOMException('Aborted', 'AbortError'))
    }
  }

  if (options.signal) {
    abortListener = () => stop()
    if (options.signal.aborted) stop()
    else options.signal.addEventListener('abort', abortListener, { once: true })
  }

  const fail = (error: unknown) => {
    const normalized = toError(error)
    if (stopped) return
    publish('failed', normalized.message)
    if (!firstDataSettled) {
      firstDataSettled = true
      rejectFirstData(normalized)
    } else {
      options.onError?.(normalized)
      rejectDone(normalized)
    }
    stop()
  }

  const withUpdateEnd = (callback: () => void): Promise<void> => {
    const buffer = sourceBuffer
    if (!buffer) return Promise.reject(new Error('The media source buffer is not ready.'))
    return new Promise((resolve, reject) => {
      let waitingForExistingUpdate = false
      const cleanup = () => {
        buffer.removeEventListener('updateend', onUpdateEnd)
        buffer.removeEventListener('error', onError)
        executor.signal.removeEventListener('abort', onAbort)
      }
      const onUpdateEnd = () => {
        if (waitingForExistingUpdate) {
          waitingForExistingUpdate = false
          buffer.removeEventListener('updateend', onUpdateEnd)
          buffer.removeEventListener('error', onError)
          start()
          return
        }
        cleanup()
        resolve()
      }
      const onError = () => {
        cleanup()
        reject(new Error('The media source buffer failed.'))
      }
      const onAbort = () => {
        cleanup()
        reject(new DOMException('Aborted', 'AbortError'))
      }
      const start = () => {
        if (executor.signal.aborted) {
          onAbort()
          return
        }
        if (buffer.updating) {
          waitingForExistingUpdate = true
          buffer.addEventListener('updateend', onUpdateEnd)
          buffer.addEventListener('error', onError)
          return
        }
        buffer.addEventListener('updateend', onUpdateEnd)
        buffer.addEventListener('error', onError)
        try {
          callback()
          if (!buffer.updating) {
            cleanup()
            resolve()
          }
        } catch (error) {
          cleanup()
          reject(error)
        }
      }
      executor.signal.addEventListener('abort', onAbort, { once: true })
      start()
    })
  }

  const trimBuffer = async (aggressive: boolean) => {
    const buffer = sourceBuffer
    if (!buffer || buffer.updating) return
    const now = performance.now()
    if (!aggressive) {
      if (now - lastTrimAt < TRIM_INTERVAL_MS) return
      updateBufferedAhead()
      // Removing media makes MSE churn. Only do it once the forward buffer is
      // healthy; trimming while the player is close to starving makes stutter
      // worse.
      if (bufferedAhead < MAX_BUFFER_AHEAD / 2) return
    }
    const ranges = video.buffered
    if (!ranges.length) return
    const start = ranges.start(0)
    const keepBehind = aggressive ? 5 : TRIM_KEEP_BEHIND
    if (video.currentTime - start <= keepBehind) return
    const removeEnd = Math.max(start, video.currentTime - keepBehind)
    lastTrimAt = now
    try {
      await withUpdateEnd(() => buffer.remove(start, removeEnd))
    } catch {
      // Trimming is best-effort; playback can continue with the existing range.
    }
  }

  const appendChunk = async (data: Uint8Array) => {
    const buffer = sourceBuffer
    if (!buffer) throw new Error('The media source buffer is not ready.')
    const bytes = data as unknown as BufferSource
    try {
      await withUpdateEnd(() => {
        buffer.appendBuffer(bytes)
      })
    } catch (error) {
      if (!isQuotaError(error)) throw error
      await trimBuffer(true)
      await sleep(150)
      await withUpdateEnd(() => {
        buffer.appendBuffer(bytes)
      })
    }
  }

  const waitForBufferRoom = async () => {
    // Apply backpressure to the conversion so we do not buffer minutes of
    // media on devices with little memory. Live playback catches up naturally.
    for (;;) {
      if (stopped) throw new DOMException('Aborted', 'AbortError')
      updateBufferedAhead()
      if (bufferedAhead <= MAX_BUFFER_AHEAD) return
      await sleep(250)
    }
  }

  try {
    if (stopped) throw new DOMException('Aborted', 'AbortError')
    publish('preparing')

    let streamSource: ReadableStreamSource | UrlSource
    if (options.hls) {
      streamSource = new UrlSource(options.url)
      input = new Input({ source: streamSource, formats: HLS_FORMATS })
    } else {
      const response = await fetchLiveStream(options.url, executor.signal)
      if (!response.body) throw new Error('The provider stream has no body.')
      const reader = response.body.getReader()
      const countedBody = new ReadableStream<Uint8Array>({
        async pull(controller) {
          try {
            const { done: complete, value } = await reader.read()
            if (complete) {
              controller.close()
              return
            }
            controller.enqueue(value)
          } catch (error) {
            if (!executor.signal.aborted) {
              controller.error(error)
              return
            }
            try { controller.close() } catch { /* stream may already be canceled */ }
          }
        },
        cancel(reason) {
          return reader.cancel(reason)
        },
      })
      streamSource = new ReadableStreamSource(countedBody)
      input = new Input({ source: streamSource, formats: [MPEG_TS] })
    }

    const [videoTrack, audioTrack] = await Promise.all([
      input.getPrimaryVideoTrack(),
      input.getPrimaryAudioTrack(),
    ])
    if (!videoTrack) throw new Error('The stream has no video track.')
    if (!audioTrack) throw new Error('The stream has no audio track.')
    if (stopped) throw new DOMException('Aborted', 'AbortError')

    sourceCodec = (await audioTrack.getCodec()) ?? sourceCodec ?? 'unknown'
    if (!isCompatAudioCodec(sourceCodec)) {
      throw new Error(`The stream reports ${audioCodecLabel(sourceCodec)} audio, which does not need conversion.`)
    }

    const videoCodecString = await videoTrack.getCodecParameterString()
    if (!videoCodecString) throw new Error('Could not determine the video codec of this stream.')
    if (!supportsVideoInMp4(mediaSourceCtor, videoCodecString)) {
      const label = videoTrack.codec?.toUpperCase() ?? 'video'
      throw new Error(`This browser cannot play the channel's ${label} video in MP4 (${videoCodecString}). Try a lower quality of the channel.`)
    }

    target = await chooseAudioTarget(mediaSourceCtor)

    mediaSource = new mediaSourceCtor()
    if (mediaSourceCtor === (window as unknown as { ManagedMediaSource?: typeof MediaSource }).ManagedMediaSource) {
      try { video.disableRemotePlayback = true } catch { /* ignore */ }
      try {
        video.srcObject = mediaSource
      } catch {
        objectUrl = URL.createObjectURL(mediaSource)
        video.src = objectUrl
      }
    } else {
      objectUrl = URL.createObjectURL(mediaSource)
      video.src = objectUrl
    }
    await waitForSourceOpen(mediaSource, executor.signal)
    try { mediaSource.duration = Infinity } catch { /* live duration is optional */ }

    let output: Output
    const writable = new WritableStream<StreamTargetChunk>({
      write: async (chunk) => {
        if (stopped) throw new DOMException('Aborted', 'AbortError')
        if (!sourceBuffer) {
          const mimeType = await output.getMimeType()
          const bufferMimeType = sourceBufferMimeType(mediaSourceCtor, mimeType)
          if (!mediaSourceCtor.isTypeSupported(bufferMimeType)) {
            throw new Error(`This browser cannot play the converted stream (${mimeType}). Try a lower quality of the channel.`)
          }
          sourceBuffer = mediaSource!.addSourceBuffer(bufferMimeType)
          sourceBuffer.mode = 'segments'
        }
        await waitForBufferRoom()
        await trimBuffer(false)
        await appendChunk(chunk.data)
        lastChunkAt = performance.now()
        updateBufferedAhead()
        maybeStartPlayback()
      },
    })
    output = new Output({
      format: new Mp4OutputFormat({ fastStart: 'fragmented', minimumFragmentDuration: 1 }),
      target: new StreamTarget(writable),
    })

    conversion = await Conversion.init({
      input,
      output,
      tracks: options.hls ? 'primary' : 'all',
      showWarnings: false,
      video: (track) => track === videoTrack ? {} : { discard: true },
      audio: (track) => track === audioTrack
        ? { codec: target!.codec, numberOfChannels: 2, sampleRate: 48_000 }
        : { discard: true },
    })

    const lostVideo = conversion.discardedTracks.some(
      (entry) => entry.track === videoTrack && entry.reason !== 'discarded_by_user',
    )
    const lostAudio = conversion.discardedTracks.some(
      (entry) => entry.track === audioTrack && entry.reason !== 'discarded_by_user',
    )
    if (!conversion.isValid || lostVideo || lostAudio) {
      throw new Error('The browser cannot convert this stream without re-encoding the video.')
    }

    for (const track of conversion.output.tracks) {
      if (track.source instanceof EncodedVideoPacketSource) {
        const addPacket = track.source.add.bind(track.source)
        track.source.add = (packet, meta) => {
          hasSubmittedVideoSample = true
          return addPacket(packet, meta)
        }
      } else if (track.source instanceof VideoSampleSource) {
        const addSample = track.source.add.bind(track.source)
        track.source.add = (sample, encodeOptions) => {
          hasSubmittedVideoSample = true
          return addSample(sample, encodeOptions)
        }
      } else if (track.source instanceof AudioSampleSource) {
        const addSample = track.source.add.bind(track.source)
        track.source.add = (sample) => {
          hasSubmittedAudioSample = true
          return addSample(sample)
        }
      }
    }

    statusTimer = window.setInterval(() => {
      if (stopped) return
      updateBufferedAhead()
      publish(video.readyState >= HTMLMediaElement.HAVE_FUTURE_DATA ? 'playing' : 'buffering')
    }, STATUS_INTERVAL_MS)

    void conversion.execute().then(
      () => {
        if (stopped) return
        window.clearInterval(statusTimer)
        window.clearInterval(fragmentFlushTimer)
        if (mediaSource?.readyState === 'open' && sourceBuffer && !sourceBuffer.updating) {
          try { mediaSource.endOfStream() } catch { /* ignore */ }
        }
        resolveDone()
      },
      (error) => {
        if (stopped) return
        fail(error)
      },
    )
    fragmentFlushTimer = window.setInterval(() => {
      if (stopped || fragmentFlushInFlight || !hasSubmittedVideoSample || !hasSubmittedAudioSample) return
      const now = performance.now()
      const minGap = firstDataSettled ? FRAGMENT_FLUSH_PLAYING_MS : FRAGMENT_FLUSH_STARTUP_MS
      if (now - lastForcedFlushAt < minGap) return
      // Never cut a fragment the muxer just produced on its own. Forcing a
      // flush on every tick created many sub-second fragments that started
      // mid-GOP, which is what made playback choppy on slower devices.
      if (now - lastChunkAt < minGap) return
      lastForcedFlushAt = now
      fragmentFlushInFlight = true
      void Promise.resolve()
        .then(() => forceOutputFragment(output))
        .catch((error: unknown) => {
          if (!stopped) fail(error)
        })
        .finally(() => {
          fragmentFlushInFlight = false
        })
    }, FRAGMENT_FLUSH_TICK_MS)

    // Wait for the first converted chunk, but do not leave the player hanging
    // forever if the provider never sends decodable audio.
    let timeout: number | undefined
    const timedOut = new Promise<never>((_resolve, reject) => {
      timeout = window.setTimeout(
        () => reject(new Error('Timed out waiting for the converted stream to buffer.')),
        STARTUP_TIMEOUT_MS,
      )
    })
    try {
      await Promise.race([firstData, timedOut])
    } finally {
      window.clearTimeout(timeout)
    }
    if (stopped) throw new DOMException('Aborted', 'AbortError')
    publish('playing')

    return { done, stop }
  } catch (error) {
    stop()
    throw error
  }
}
