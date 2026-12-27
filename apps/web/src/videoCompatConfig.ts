/**
 * Helpers for the video track passed through the audio compatibility muxer.
 *
 * Mediabunny's MPEG-TS demuxer exposes AVC/HEVC packets in Annex B format and
 * does not attach a decoder configuration record to the track metadata. The MP4
 * muxer therefore derives the record from the first packet it receives, which
 * only works when that packet carries the stream's SPS/PPS (and VPS for HEVC).
 * Live streams often begin at a keyframe whose parameter sets were sent in an
 * earlier packet, so prepend them when they are missing.
 */

export type CompatVideoCodec = 'avc' | 'hevc'

export type VideoParameterSet = {
  type: number
  /** NAL unit prefixed with a 4-byte Annex B start code. */
  bytes: Uint8Array
}

type AvcRecordLike = {
  sequenceParameterSets?: ArrayLike<Uint8Array> | null
  pictureParameterSets?: ArrayLike<Uint8Array> | null
}

type HevcRecordLike = {
  arrays?: ArrayLike<{
    nalUnitType?: number
    nalUnits?: ArrayLike<Uint8Array> | null
  }> | null
}

type ElementaryStreamInfoLike = {
  avcCodecInfo?: AvcRecordLike | null
  hevcCodecInfo?: HevcRecordLike | null
}

type InternalBackingLike = {
  elementaryStream?: { info?: ElementaryStreamInfoLike | null } | null
  backingVideoTrack?: InternalBackingLike | null
  backingTrack?: InternalBackingLike | null
  metadataInputTrack?: { _backing?: InternalBackingLike | null } | null
  internalTrack?: { backingTrack?: InternalBackingLike | null } | null
  _backing?: InternalBackingLike | null
}

const START_CODE = new Uint8Array([0, 0, 0, 1])

function concatBytes(parts: Uint8Array[]): Uint8Array {
  let size = 0
  for (const part of parts) size += part.byteLength
  const result = new Uint8Array(size)
  let offset = 0
  for (const part of parts) {
    result.set(part, offset)
    offset += part.byteLength
  }
  return result
}

function findElementaryStreamInfo(track: unknown): ElementaryStreamInfoLike | null {
  const queue: unknown[] = [(track as { _backing?: unknown } | null)?._backing]
  const seen = new Set<unknown>()

  while (queue.length) {
    const current = queue.shift()
    if (!current || typeof current !== 'object' || seen.has(current)) continue
    seen.add(current)

    const backing = current as InternalBackingLike
    const info = backing.elementaryStream?.info
    if (info) return info

    queue.push(
      backing.backingVideoTrack,
      backing.backingTrack,
      backing.metadataInputTrack?._backing,
      backing.internalTrack?.backingTrack,
      backing._backing,
    )
  }

  return null
}

function toAnnexBParameterSet(unit: Uint8Array | undefined, codec: CompatVideoCodec): VideoParameterSet | null {
  if (!unit || unit.byteLength === 0) return null
  const header = unit[0]!
  const type = codec === 'avc' ? header & 0x1f : (header >> 1) & 0x3f
  return {
    type,
    bytes: concatBytes([START_CODE, unit]),
  }
}

function avcParameterSets(record: AvcRecordLike | null | undefined): VideoParameterSet[] {
  if (!record) return []
  const sets: VideoParameterSet[] = []
  const add = (units: ArrayLike<Uint8Array> | null | undefined) => {
    if (!units) return
    for (let i = 0; i < units.length; i++) {
      const set = toAnnexBParameterSet(units[i], 'avc')
      if (set) sets.push(set)
    }
  }
  add(record.sequenceParameterSets)
  add(record.pictureParameterSets)
  return sets
}

function hevcParameterSets(record: HevcRecordLike | null | undefined): VideoParameterSet[] {
  if (!record?.arrays) return []
  const sets: VideoParameterSet[] = []
  for (let i = 0; i < record.arrays.length; i++) {
    const array = record.arrays[i]
    // Only VPS, SPS and PPS belong in front of the first access unit.
    if (!array || array.nalUnitType === undefined) continue
    if (array.nalUnitType !== 32 && array.nalUnitType !== 33 && array.nalUnitType !== 34) continue
    const units = array.nalUnits
    if (!units) continue
    for (let j = 0; j < units.length; j++) {
      const set = toAnnexBParameterSet(units[j], 'hevc')
      if (set) sets.push(set)
    }
  }
  return sets
}

/**
 * Reads the parameter sets the MPEG-TS demuxer already extracted while
 * initializing the video track. Returns an empty list when the track has a
 * decoder configuration record or is not backed by an MPEG-TS demuxer.
 */
export function getAnnexBVideoParameterSets(
  videoTrack: unknown,
  codec: CompatVideoCodec,
): VideoParameterSet[] {
  const info = findElementaryStreamInfo(videoTrack)
  if (!info) return []
  return codec === 'avc'
    ? avcParameterSets(info.avcCodecInfo)
    : hevcParameterSets(info.hevcCodecInfo)
}

function readNalUnitTypes(data: Uint8Array, codec: CompatVideoCodec): Set<number> {
  const types = new Set<number>()
  for (let i = 0; i + 3 < data.length; i++) {
    if (data[i] !== 0 || data[i + 1] !== 0 || data[i + 2] !== 1) continue
    const header = data[i + 3]!
    const type = codec === 'avc' ? header & 0x1f : (header >> 1) & 0x3f
    types.add(type)
    i += 3
  }
  return types
}

/**
 * Returns packet data with any required Annex B parameter sets prepended, or
 * `null` when the packet already carries everything the muxer needs.
 */
export function prependMissingVideoParameterSets(
  data: Uint8Array,
  codec: CompatVideoCodec,
  parameterSets: VideoParameterSet[],
): Uint8Array | null {
  if (parameterSets.length === 0) return null

  const present = readNalUnitTypes(data, codec)
  const requiredTypes = codec === 'avc' ? [7, 8] : [33, 34]
  const hasRequired = requiredTypes.every((type) => present.has(type))
  const needsVps = codec === 'hevc'
    && parameterSets.some((set) => set.type === 32)
    && !present.has(32)
  if (hasRequired && !needsVps) return null

  const missing = parameterSets.filter((set) => !present.has(set.type))
  if (missing.length === 0) return null
  return concatBytes([...missing.map((set) => set.bytes), data])
}
