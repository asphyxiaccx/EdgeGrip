"""Generate four RGBA PNG images in a Windows ICO using the Python standard library."""
from pathlib import Path
import struct
import zlib

def chunk(kind, payload):
    return struct.pack('>I', len(payload)) + kind + payload + struct.pack('>I', zlib.crc32(kind + payload))

def pixel(x, y):
    # Mirror one rounded grip over both axes, matching the four tray brackets.
    x, y = min(x, 32 - x), min(y, 32 - y)
    dx, dy = x - 3.5, y - 3.5
    clamp = lambda n: max(0, min(7.5, n))
    if min(dx * dx + (dy - clamp(dy)) ** 2, dy * dy + (dx - clamp(dx)) ** 2) < 1.65 ** 2:
        return (61, 185, 255, 255)
    radius = ((max(10.5 - x, 0)) ** 2 + (max(10.5 - y, 0)) ** 2) ** .5
    if 2.1 <= radius <= 3.9:
        return (229, 242, 250, 225)
    return (0, 0, 0, 0)

def render(size):
    data = bytearray()
    for y in range(size):
        data.append(0)
        for x in range(size):
            samples = [pixel((x + (sx + .5) / 4) * 32 / size, (y + (sy + .5) / 4) * 32 / size)
                       for sx in range(4) for sy in range(4)]
            alpha = sum(v[3] for v in samples)
            data.extend(round(sum(v[c] * v[3] for v in samples) / alpha) if alpha else 0 for c in range(3))
            data.append(round(alpha / 16))
    header = struct.pack('>IIBBBBB', size, size, 8, 6, 0, 0, 0)
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', header) + chunk(b'IDAT', zlib.compress(data, 9)) + chunk(b'IEND', b'')

sizes = [16, 32, 48, 256]
images = [render(s) for s in sizes]
directory = bytearray(struct.pack('<HHH', 0, 1, len(images)))
offset = 6 + 16 * len(images)
for size, image in zip(sizes, images):
    directory.extend(struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(image), offset))
    offset += len(image)
path = Path(__file__).resolve().parents[1] / 'src/EdgeGrip.App/Assets/EdgeGrip.ico'
path.parent.mkdir(exist_ok=True)
path.write_bytes(directory + b''.join(images))
print('Generated ICO:', sizes, path.stat().st_size, 'bytes')
