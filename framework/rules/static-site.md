---
paths:
  - "**/*.html"
  - "**/*.css"
  - "**/sitemap.xml"
---

# Static site
- Semantic HTML (`header`, `nav`, `main`, `footer`), one `h1` per page, `lang` on `html`.
- Accessibility: `alt` on images, visible focus, AA contrast, keyboard navigation.
- Optimized images (WebP/AVIF, `width`/`height`, `loading="lazy"` below the fold).
- Basic SEO: `title`, `meta description`, `canonical`, Open Graph, `sitemap.xml` and `robots.txt`.
- No heavy build step: simple CSS/JS, few dependencies, no third-party script without need.
