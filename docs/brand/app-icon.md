# Small Yuki app icon

Redesigned 2026-10-31 with the built-in imagegen tool. The cream chihuahua remains the identity; the new compact head/ear silhouette, restrained sculpted shading and deep indigo tile replace the elongated outlined drawing. No lettering is baked into the image.

Canonical source: `src/SmallYuki.Control/wwwroot/assets/brand/small-yuki-logo.png` (1254×1254 RGBA, transparent tile corners). The original generated image remains in the tool output folder. The old SVG is historical artwork, not the current build source.

## Reproduce derivatives

```bash
scripts/generate-brand-assets.sh \
  src/SmallYuki.Control/wwwroot/assets/brand/small-yuki-logo.png \
  src/SmallYuki.Control/wwwroot/assets/brand
scripts/generate-macos-icon.sh \
  src/SmallYuki.Control/wwwroot/assets/brand/small-yuki-logo.png \
  /absolute/output/AppIcon.icns
```

The browser uses 32px favicon, 64px brand mark and 180px touch icon. Native ICNS contains 16/32/128/256/512pt representations at 1× and 2×. Legacy SVG input remains supported by the existing rendering scripts. Derivatives were visually inspected at 16/32/180px and round-tripped through iconutil; this is not a representative user study or platform-wide optical qualification.

## Final generation prompt

Redesign the application icon for Small Yuki, a friendly local AI assistant. The attached image is the existing app icon and a reference for its cream chihuahua identity, not a style to copy. Produce one substantially redesigned, polished macOS app icon, square 1024x1024, no text. A single expressive cream-and-sand chihuahua head centered on a rich indigo rounded-square tile. Change the narrow elongated cartoon face into a compact, balanced, beautifully sculpted silhouette: broad large upright ears, softer wider cheeks, short muzzle, dark ink eyes with tiny restrained highlights and a simple dark nose. Calm, attentive, intelligent, warm expression, not goofy. Premium restrained dimensional illustration, clean large rounded shapes, subtle matte enamel/soft clay shading and a coherent gentle upper-left light. Strong silhouette and broad contrast readable at 16–32 pixels; very few facial details. Balanced generous negative space and safe inset so ears do not touch the tile edges. Indigo retains continuity with the original identity but use deeper sophisticated blue-violet rather than bright candy purple. The rounded-square tile is the only background. Outside its corners is true transparency. Keep the entire icon visible and centered; no scene, mockup, border, extra frame, drop shadow beyond the canvas, glass capsule, speech bubble, headset, robot features, badges, letters, typography, watermarks, or other objects. Deliver a finished production app icon, not a presentation sheet.
