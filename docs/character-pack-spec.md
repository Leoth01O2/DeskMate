# Character Pack Specification (`schemaVersion: 1`)

DeskMate loads character packs from:
1. Built-in packs: `<AppDirectory>/assets/characters/<id>/`
2. User custom packs: `%AppData%\DeskMate\characters\<id>\` (overrides built-in pack if the `id` matches)

## Folder Layout

```text
my-character/
├── character.json
├── sheet.png          # Or multiple sheet PNGs referenced per clip
└── preview.png        # Optional 128x128 preview thumbnail
```

## `character.json` Schema

```json
{
  "schemaVersion": 1,
  "id": "my-character",
  "name": "My Pet",
  "author": "Your Name",
  "version": "1.0.0",
  "descriptionVi": "Mô tả tiếng Việt",
  "descriptionEn": "English description",
  "renderHint": "smooth",
  "frameWidth": 256,
  "frameHeight": 256,
  "defaultScale": 0.65,
  "anchor": { "x": 0.5, "y": 0.9141 },
  "preview": "preview.png",
  "animations": {
    "idle": { "sheet": "sheet.png", "row": 0, "colStart": 0, "frames": 6, "fps": 6, "loop": true, "allowFlipX": true },
    "walk": { "sheet": "sheet.png", "row": 1, "colStart": 0, "frames": 8, "fps": 14, "loop": true, "allowFlipX": true }
  },
  "dialogues": {
    "vi": {
      "greet": ["Xin chào!"],
      "click": ["Có mình đây!"],
      "pet": ["Thích quá~"],
      "drag": ["Đang bay nè!"],
      "idle": ["Đang nghỉ ngơi..."],
      "breakReminder": ["Bạn đã làm việc {minutes} phút rồi, nghỉ một chút nhé!"]
    },
    "en": {
      "greet": ["Hello!"],
      "breakReminder": ["{minutes} min elapsed — take a quick stretch!"]
    }
  }
}
```

## Supported Animation State Keys

| Key | Purpose | Required |
| :--- | :--- | :--- |
| `idle` | Standing & breathing | **Yes** |
| `walk` | Horizontal movement (facing **right** by default; flipped automatically for left) | Recommended |
| `sit` | Sitting/resting on surface | Optional |
| `sleep` | Low-FPS sleeping animation | Optional |
| `happy` | Click / head-patting reaction | Optional |
| `surprised` | Woken abruptly from sleep | Optional |
| `drag` | Held in the air by cursor | Optional |
| `fall` | Falling under gravity | Optional |
| `action` | Double-click / autonomous special trick | Optional |
| `wave` | Break reminder prompt pose | Optional |

Missing optional clips automatically fall back to `idle`.

## Render Hints

- `"smooth"`: High-quality bicubic scaling for cel-shaded, painted, or vector-style characters.
- `"pixel"`: Nearest-neighbor scaling preserving razor-sharp edges for pixel art.

## Security & Safety Limits

- `id` must match `^[a-z0-9][a-z0-9-_]{1,63}$`.
- All asset paths must stay strictly inside the character pack directory (path traversal `..` and rooted paths are rejected).
- `frameWidth` and `frameHeight` must be `16..1024` px; total sprite sheet dimensions cannot exceed `8192x8192` px.
