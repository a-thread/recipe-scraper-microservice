# Recipe Scraper Microservice

A minimal API that imports recipes from web pages, images, and PDFs.

## Features

- Scrape recipe pages with AngleSharp: `GET /?url=<recipe-page>`
- Per-serving nutrition (`nutrition`: `calories`, `protein`, `carbs`, `fat`) read from the page's
  schema.org Recipe JSON-LD when it publishes all four values; `null` otherwise, and always `null`
  for image and PDF imports
- OCR photographed recipes with Tesseract: `POST /import/images`
- Import all recipes from a text-based cookbook PDF: `POST /import/pdf/bulk`
- API key or Supabase user authentication, rate limiting, and protection against server-side request forgery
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
dotnet run --project src/RecipeScraper.Presentation
```

Open `/swagger`, or try:

```bash
curl -G http://localhost:5004/ \
  --data-urlencode "url=https://example.com/some-recipe"
```

## Access and configuration

Authentication is **off unless `REQUIRE_AUTH=true`**. When on, `GET /` and both `POST /import/*`
endpoints accept either of:

- `X-Api-Key: <API_KEY>`, for a server calling the service. Keep it out of browser and app bundles,
  where anyone can read it.
- `Authorization: Bearer <token>`, the access token of a user signed in to the `SUPABASE_URL`
  project. The token is verified against the project's published signing keys, so no Supabase secret
  is needed. Anonymous sign-ins are refused. Anyone who can create an account in the project can get
  such a token, so it identifies a caller but says nothing about what they have paid for.

`/healthz` and `/swagger` are always open. Settings are environment variables:

| Variable | Default | Effect |
| --- | --- | --- |
| `REQUIRE_AUTH` | `false` | `true` refuses callers without a valid key or token (`401`). |
| `API_KEY` | none | The server secret, for example `openssl rand -base64 32`. Never commit it. |
| `SUPABASE_URL` | none | `https://<ref>.supabase.co`, whose signed-in users are admitted. |
| `RATE_LIMIT_PER_MINUTE` | `60` | Requests per minute for each user, and for the API key as a whole, then `429`. |

With `REQUIRE_AUTH=true` and neither `API_KEY` nor `SUPABASE_URL` set, the protected endpoints answer
`503`. While it is off, all callers share one rate-limit window.

CORS allows any origin. Access is decided by these headers, and no cookies are involved.

### Fetching user-supplied URLs

Only `http` and `https` URLs are fetched. Every connection, including each redirect, resolves the
host and connects only if all of its addresses are public. This client ignores `HTTP_PROXY`, and
does not log the URLs it fetches.

## Image import

Accepts up to six JPEG, PNG, or WebP images, with a 10 MB limit per image. Tesseract must be on
`PATH`, or configured with `Ocr:TesseractExecutable`.

```bash
curl -X POST http://localhost:5004/import/images \
  -F "images=@page1.jpg" -F "images=@page2.jpg"
```

The result is a draft containing the detected title, ingredients, instructions, times, and servings.

## PDF import

Accepts a text-based PDF up to 20 MB and returns every recipe it finds. The parser uses
[PdfPig](https://github.com/UglyToad/PdfPig) and supports the cookbook's fixed two-column layout.
Scanned PDFs require the image endpoint instead.

```bash
curl -X POST http://localhost:5004/import/pdf/bulk \
  -F "file=@cookbook.pdf;type=application/pdf"
```

## Test and deploy

```bash
dotnet test
docker build -t recipe-scraper-api .
docker run -p 8080:8080 recipe-scraper-api
```

## Known limitations

- The cache is local to each application instance.
- One shared API key; rate-limit windows are kept per application instance.
