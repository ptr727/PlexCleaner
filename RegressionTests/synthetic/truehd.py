"""Write a small TrueHD stream bit by bit, since no FFmpeg encoder writes the case it is for.

The stream has three layers, for stereo, 5.1, and 7.1, as a TrueHD track on a disc has.
A 7.1 decode plays the last layer alone. Every checksum in the stream is correct.
In one block, one channel of one layer has a ``quant_step_size`` above its ``huff_lsbs``, and FFmpeg rejects that block.
A healthy TrueHD track from a disc can hold such blocks in its 5.1 layer.
The field names are the ones in FFmpeg's ``mlpdec.c``.
"""

import math
from functools import cache
from typing import NamedTuple

from hevc_nal import BitWriter

SAMPLES = 40
BLOCKS = 2
SYNC_INTERVAL = 128
# The samples repeat after this many access units
PERIOD = 6
QUANT_STEP = 14
SAMPLE_BITS = 8
ODD_CHANNEL = 3


class Layer(NamedTuple):
    channels: int
    noise_type: int


LAYERS = (Layer(2, 0), Layer(6, 0), Layer(8, 1))
PLAYED_LAYER = len(LAYERS) - 1


def _crc(data: bytes, poly: int, width: int, start: int = 0) -> int:
    top, mask, crc = 1 << (width - 1), (1 << width) - 1, start
    for byte in data:
        crc ^= byte << (width - 8)
        for _ in range(8):
            crc = ((crc << 1) ^ poly if crc & top else crc << 1) & mask
    return crc


def _parity(data: bytes) -> int:
    parity = 0
    for byte in data:
        parity ^= byte
    return parity


def _major_sync() -> bytes:
    bits = BitWriter()
    for value, count in (
        (0xF8726FBA, 32),
        (0, 4),  # 48 kHz
        (0, 8),
        (0x0F, 5),  # 5.1
        (0, 2),
        (0x4F, 13),  # 7.1
        (0xB752, 16),
        (0, 32),
        (1, 1),  # Variable bitrate
        (0x400, 15),
        (len(LAYERS), 4),
        (0, 4),
        (0x7C, 8),
        (0, 64),
    ):
        bits.write(value, count)
    header = bits.to_bytes()
    crc = _crc(header[:-2], 0x2D, 16).to_bytes(2, "big")
    return header + bytes(a ^ b for a, b in zip(crc, header[-2:], strict=True))


def _restart_header(layer: Layer, unit: int, lossless: int) -> BitWriter:
    bits = BitWriter()
    for value, count in (
        (3, 2),  # The parameter flag and the restart flag, which come before the header
        (0x31EA >> 1, 13),
        (layer.noise_type, 1),
        (unit * SAMPLES & 0xFFFF, 16),
        (0, 4),
        (layer.channels - 1, 4),
        (layer.channels - 1, 4),
        (0, 47),
        (lossless, 8),
        (0, 16),
    ):
        bits.write(value, count)
    for channel in range(layer.channels):
        bits.write(channel, 6)
    # The checksum leaves out the two flags, and takes the bits after the last whole byte one by one
    whole, rest = divmod(len(bits), 8)
    data = bits.to_bytes()
    crc = _crc(bytes([data[0] & 0x3F]) + data[1 : whole - 1], 0x1D, 8) ^ data[whole - 1]
    for index in range(rest):
        crc = (crc << 1 ^ 0x1D if crc & 0x80 else crc << 1) & 0xFF
        crc ^= data[whole] >> (7 - index) & 1
    bits.write(crc, 8)
    return bits


def _parameters(bits: BitWriter, layer: Layer, odd: bool) -> None:
    bits.write(1, 2)
    bits.write(SAMPLES // BLOCKS, 9)
    bits.write(1, 3)
    for _ in range(layer.channels):
        bits.write(QUANT_STEP, 4)
    for channel in range(layer.channels):
        is_odd = odd and channel == ODD_CHANNEL
        bits.write(1, 1)
        bits.write(0, 3)
        bits.write(1 if is_odd else 0, 2)
        bits.write(QUANT_STEP - 1 if is_odd else QUANT_STEP + SAMPLE_BITS, 5)


def _sample(position: int, channel: int) -> int:
    return round(100 * math.sin(2 * math.pi * position * (channel + 2) / (PERIOD * SAMPLES)))


@cache
def _substream(layer: Layer, unit: int, lossless: int | None, odd_block: int | None) -> bytes:
    """Return one layer of an access unit, with a restart header when ``lossless`` is given."""
    bits = BitWriter()
    if lossless is None:
        bits.write(2, 2)
    else:
        bits = _restart_header(layer, unit, lossless)
    for block in range(BLOCKS):
        is_odd = block == odd_block
        if block:
            bits.write(2, 3)
        _parameters(bits, layer, is_odd)
        for index in range(SAMPLES // BLOCKS):
            position = unit * SAMPLES + block * (SAMPLES // BLOCKS) + index
            for channel in range(layer.channels):
                if is_odd and channel == ODD_CHANNEL:
                    bits.write(4, 3)
                else:
                    value = _sample(position, channel) + (1 << (SAMPLE_BITS - 1))
                    bits.write(value, SAMPLE_BITS)
    bits.write(1, 1)
    if len(bits) % 16:
        bits.write(0, 16 - len(bits) % 16)
    data = bits.to_bytes()
    return data + bytes([_parity(data) ^ 0xA9, _crc(data[:-1], 0x63, 8, 0x3C) ^ data[-1]])


@cache
def _lossless_check(unit: int) -> int:
    check = 0
    for position in range(unit * SAMPLES, (unit + 1) * SAMPLES):
        for channel in range(LAYERS[PLAYED_LAYER].channels):
            check ^= ((_sample(position, channel) << QUANT_STEP) & 0xFFFFFF) << channel
    return check & 0xFFFFFFFF


def build_stream(units: int, odd_layer: int, odd_unit: int) -> bytes:
    """Return ``units`` access units, with the rejected block in ``odd_layer`` at ``odd_unit``."""
    # FFmpeg reads only the first block of a layer that it does not play
    # A played layer keeps its first block, so the unit still has samples to output
    odd_block = BLOCKS - 1 if odd_layer == PLAYED_LAYER else 0
    out = bytearray()
    lossless = 0
    for unit in range(units):
        restart = unit % SYNC_INTERVAL == 0
        check = _parity(lossless.to_bytes(4, "big")) if restart else None
        if restart:
            lossless = 0
        lossless ^= _lossless_check(unit % PERIOD)
        parts = [
            _substream(
                layer,
                unit if restart else unit % PERIOD,
                check,
                odd_block if index == odd_layer and unit == odd_unit else None,
            )
            for index, layer in enumerate(LAYERS)
        ]
        directory = BitWriter()
        end = 0
        for part in parts:
            end += len(part) // 2
            directory.write(2 if restart else 6, 4)
            directory.write(end, 12)
        entries = directory.to_bytes()
        sync = _major_sync() if restart else b""
        words = (4 + len(sync) + len(entries)) // 2 + end
        header = words.to_bytes(2, "big") + (unit * SAMPLES & 0xFFFF).to_bytes(2, "big")
        parity = _parity(header + entries)
        nibble = (parity >> 4 ^ parity) & 0xF ^ 0xF
        out += bytes([header[0] | nibble << 4]) + header[1:] + sync + entries + b"".join(parts)
    return bytes(out)
