// Cloudflare Worker proxy that accepts STLoader in-app feedback POSTs
// and opens a GitHub Issue using a secret Fine-Grained PAT (issues:write).
// NEVER commit your PAT to git; set it via: wrangler secret put GITHUB_TOKEN

const TARGET_REPO = "KHILVANSH/STLoader";

export default {
  async fetch(request, env) {
    if (request.method === "OPTIONS") {
      return new Response(null, {
        status: 204,
        headers: {
          "Access-Control-Allow-Origin": "*",
          "Access-Control-Allow-Methods": "POST, OPTIONS",
          "Access-Control-Allow-Headers": "Content-Type"
        }
      });
    }

    if (request.method !== "POST") {
      return new Response("Method Not Allowed", { status: 405 });
    }

    if (!env.GITHUB_TOKEN) {
      return new Response("Server missing GITHUB_TOKEN secret", { status: 500 });
    }

    let payload;
    try {
      payload = await request.json();
    } catch {
      return new Response("Invalid JSON", { status: 400 });
    }

    const title = String(payload.title || "").trim().slice(0, 120);
    const details = String(payload.body || "").trim().slice(0, 4000);
    const type = String(payload.type || "feedback").toLowerCase();
    const version = String(payload.version || "unknown").slice(0, 32);
    const diagnostics = String(payload.diagnostics || "").trim().slice(0, 3000);

    if (!title || !details) {
      return new Response("Title and details are required", { status: 400 });
    }

    const label = type === "bug" ? "bug" : type === "feature" ? "enhancement" : "feedback";
    const issueBody = [
      `**Type:** ${type} | **App Version:** ${version}`,
      "",
      details,
      diagnostics ? `\n<details><summary>Sanitized Diagnostics</summary>\n\n\`\`\`\n${diagnostics}\n\`\`\`\n</details>` : ""
    ].join("\n");

    const ghResp = await fetch(`https://api.github.com/repos/${TARGET_REPO}/issues`, {
      method: "POST",
      headers: {
        "Authorization": `Bearer ${env.GITHUB_TOKEN}`,
        "Accept": "application/vnd.github+json",
        "User-Agent": "STLoader-Feedback-Worker",
        "Content-Type": "application/json"
      },
      body: JSON.stringify({
        title: `[${type.toUpperCase()}] ${title}`,
        body: issueBody,
        labels: [label]
      })
    });

    const ghText = await ghResp.text();
    return new Response(ghText, {
      status: ghResp.status,
      headers: { "Content-Type": "application/json" }
    });
  }
};
