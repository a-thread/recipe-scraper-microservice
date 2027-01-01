# Recipe Scraper Microservice

A minimal API that imports recipes from web pages, images, and PDFs.

## Features

- Scrape recipe pages with AngleSharp: `GET /?url=<recipe-page>`
- Per-serving nutrition (`nutrition`: `calories`, `protein`, `carbs`, `fat`) read from the page's
  schema.org Recipe JSON-LD when it publishes all four values; `null` otherwise, and always `null`
  for image and PDF imports
- OCR photographed recipes with Tesseract: `POST /import/images`
- Import all recipes from a text-based cookbook PDF: `POST /import/pdf/bulk`
- Shared-secret API key, rate limiting, and protection against server-side request forgery
- Swagger UI, CORS, health checks, caching, and resilient outbound HTTP

The solution uses three layers:

```
Presentation -> Infrastructure -> Core
```

`Core` contains the domain model and use cases without framework dependencies. `Infrastructure`
implements parsing, HTTP, caching, OCR, and PDF extraction. `Presentation` exposes the API and maps
domain models to response DTOs. Tests make no calls to the internet.

## Running locally

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
API_KEY=local-dev-key dotnet run --project src/RecipeScraper.Presentation
```

In PowerShell: `$env:API_KEY = "local-dev-key"` first. Open `/swagger` (use **Authorize** to enter
the key), or try:

```bash
curl -G http://localhost:5004/ -H "X-Api-Key: local-dev-key" \
  --data-urlencode "url=https://example.com/some-recipe"
```

## Access and configuration

`GET /` and both `POST /import/*` endpoints require the shared secret in an `X-Api-Key` header.
`/healthz` and `/swagger` are open. Settings are environment variables:

| Variable | Default | Effect |
| --- | --- | --- |
| `API_KEY` | none | The shared secret. Without it, the protected endpoints answer `503`. |
| `ALLOW_ANONYMOUS` | `false` | `true` turns the key check off, even if `API_KEY` is set. |
| `RATE_LIMIT_PER_MINUTE` | `60` | Requests per minute across all callers, then `429`. |

Generate a long random key (for example `openssl rand -base64 32`) and keep it out of the
repository. Call the service from a server: a key shipped in a browser or app bundle is public.

CORS allows any origin. Access is decided by the key, and no cookies are involved.

### Fetching user-supplied URLs

Only `http` and `https` URLs are fetched. Every connection, including each redirect, resolves the
host and connects only if all of its addresses are public. This client ignores `HTTP_PROXY`, and
does not log the URLs it fetches.

## Image import

Accepts up to six JPEG, PNG, or WebP images, with a 10 MB limit per image. Tesseract must be on
`PATH`, or configured with `Ocr:TesseractExecutable`.

```bash
curl -X POST http://localhost:5004/import/images -H "X-Api-Key: local-dev-key" \
  -F "images=@page1.jpg" -F "images=@page2.jpg"
```

The result is a draft containing the detected title, ingredients, instructions, times, and servings.

## PDF import

Accepts a text-based PDF up to 20 MB and returns every recipe it finds. The parser uses
[PdfPig](https://github.com/UglyToad/PdfPig) and supports the cookbook's fixed two-column layout.
Scanned PDFs require the image endpoint instead.

```bash
curl -X POST http://localhost:5004/import/pdf/bulk -H "X-Api-Key: local-dev-key" \
  -F "file=@cookbook.pdf;type=application/pdf"
```

## Test and deploy

```bash
dotnet test
docker build -t recipe-scraper-api .
docker run -p 8080:8080 -e API_KEY=local-dev-key recipe-scraper-api
```

## Known limitations

- The cache is local to each application instance.
- One shared key and one rate-limit window for all callers; the window is per application instance.
