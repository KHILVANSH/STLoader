# STLoader Feedback Cloudflare Worker

Allows STLoader users without a GitHub account to submit bug reports and feature requests directly into `KHILVANSH/STLoader` Issues without embedding your GitHub Personal Access Token (PAT) in the desktop executable.

## Setup (2 Minutes)

1. Install Wrangler CLI (`npm i -g wrangler`) and sign in (`wrangler login`).
2. Inside `docs/feedback-worker`:
   ```powershell
   wrangler secret put GITHUB_TOKEN
   ```
   Paste your Fine-Grained PAT (scoped to `KHILVANSH/STLoader` with **Issues: Read and write** permission).
3. Deploy the Worker:
   ```powershell
   wrangler deploy
   ```
4. Copy the deployed `https://stloader-feedback.<your-subdomain>.workers.dev` URL into STLoader **Settings -> Feedback Endpoint URL** (or set `"FeedbackEndpointUrl"` in `config.default.json` before publishing a new exe).
