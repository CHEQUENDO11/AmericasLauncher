#!/usr/bin/env python3
"""Posts to Discord from the GitHub workflows.

  discord.py push      one embed per commit of a push (author, title, description, link)
  discord.py release   the release notes of the tag, as one embed, pinging the release notes role

The webhook URL is read from DISCORD_WEBHOOK. Without it nothing is posted. With --dry-run the
payloads are printed instead of sent. Standard library only.
"""
import argparse
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request

# Vice City sunset: neon pink for commits, sunset orange for releases.
PINK = 0xF72585
ORANGE = 0xFF7A18

RELEASE_NOTES_ROLE = "1581028102279139388"   # the Discord role pinged on each release

PLATFORM = "Windows"
DOWNLOAD_FILE = "AmericasLauncher-{tag}-win-x64.zip"   # the asset release.yml uploads

EMBED_TITLE_MAX = 256
EMBED_DESCRIPTION_MAX = 4096
COMMIT_DESCRIPTION_MAX = 1500
RELEASE_NOTES_MAX = 3600   # leaves room for the download line in the 4096 of the description
EMBEDS_PER_MESSAGE = 10
TRAILER = re.compile(r"^(co-authored-by|signed-off-by):", re.IGNORECASE)


def post(webhook, payload, dry_run):
    # Commit messages are untrusted text: no mention in them may ping anyone.
    payload = {"username": "Cal Hampton", "allowed_mentions": {"parse": []}, **payload}
    if dry_run:
        print(json.dumps(payload, indent=2))
        return
    request = urllib.request.Request(
        webhook, data=json.dumps(payload).encode("utf-8"), method="POST",
        headers={"Content-Type": "application/json", "User-Agent": "AmericasLauncher-CI"})
    for attempt in range(2):
        try:
            urllib.request.urlopen(request, timeout=30).close()
            return
        except urllib.error.HTTPError as error:
            if error.code == 429 and attempt == 0:   # rate limited: wait as long as Discord asks, once
                time.sleep(min(float(json.loads(error.read() or b"{}").get("retry_after", 1)), 10))
                continue
            sys.exit(f"Discord answered {error.code}: {error.read().decode('utf-8', 'replace')}")


def cut(text, limit):
    return text if len(text) <= limit else text[:limit - 1].rstrip() + "…"


def push_embeds(event, repository):
    branch = event["ref"].removeprefix("refs/heads/")
    commits = event.get("commits", [])
    embeds = []
    for commit in commits[:EMBEDS_PER_MESSAGE]:
        title, _, body = commit["message"].partition("\n")
        body = "\n".join(line for line in body.strip().splitlines() if not TRAILER.match(line)).strip()
        author = commit["author"]
        user = author.get("username")
        embeds.append({
            "color": PINK,
            "author": {
                "name": f"{author['name']} pushed to {PLATFORM}",
                **({"url": f"https://github.com/{user}", "icon_url": f"https://github.com/{user}.png"} if user else {}),
            },
            "title": cut(title, EMBED_TITLE_MAX),
            "url": commit["url"],
            "description": cut(body, COMMIT_DESCRIPTION_MAX),
            "footer": {"text": f"{repository} · {commit['id'][:7]}"},
            "timestamp": commit["timestamp"],
        })
    return embeds, max(len(commits) - EMBEDS_PER_MESSAGE, 0)


def table_to_code_block(notes):
    """Discord does not draw Markdown tables: keep each one readable as a code block."""
    lines, out, in_table = notes.splitlines(), [], False
    for line in lines:
        is_row = line.lstrip().startswith("|")
        if is_row and not in_table:
            out.append("```")
        elif not is_row and in_table:
            out.append("```")
        in_table = is_row
        out.append(line)
    if in_table:
        out.append("```")
    return "\n".join(out)


def release_embed(tag, repository, notes_dir):
    page = f"https://github.com/{repository}/releases/tag/{tag}"
    download = f"https://github.com/{repository}/releases/download/{tag}/{DOWNLOAD_FILE.format(tag=tag)}"
    path = os.path.join(notes_dir, f"{tag}.md")
    if os.path.isfile(path):
        notes = table_to_code_block(open(path, encoding="utf-8").read().strip())
        if len(notes) > RELEASE_NOTES_MAX:   # cut at the end of a line, never inside a link
            notes = notes[:RELEASE_NOTES_MAX].rsplit("\n", 1)[0]
            if notes.count("```") % 2:   # the cut fell inside a table: close its code block
                notes += "\n```"
            notes += f"\n\n…and more: [full changelog]({page})"
    else:
        notes = f"No release notes for this version. See the [release page]({page})."
    description = (
        f"**Respect +** a new {PLATFORM} build is ready.\n\n"
        f"**Download:** [{DOWNLOAD_FILE.format(tag=tag)}]({download})\n\n"
        f"**What's new**\n{notes}")
    return {
        "color": ORANGE,
        "title": f"🌴 MISSION PASSED · Americas Launcher {tag}",
        "url": page,
        "description": cut(description, EMBED_DESCRIPTION_MAX),
        "footer": {"text": f"{repository} · {PLATFORM}"},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=["push", "release"])
    parser.add_argument("--dry-run", action="store_true", help="print the payloads instead of posting them")
    args = parser.parse_args()

    webhook = os.environ.get("DISCORD_WEBHOOK", "")
    if not webhook and not args.dry_run:
        print("::notice::No Discord webhook secret is set: nothing posted.")
        return
    repository = os.environ["GITHUB_REPOSITORY"]

    if args.command == "push":
        # The event file is read directly: commit messages never pass through the shell or the workflow expressions.
        with open(os.environ["GITHUB_EVENT_PATH"], encoding="utf-8") as event_file:
            embeds, hidden = push_embeds(json.load(event_file), repository)
        if not embeds:   # a branch delete or a push without new commits
            return
        post(webhook, {"content": f"…and {hidden} more commits." if hidden else "", "embeds": embeds}, args.dry_run)
    else:
        embed = release_embed(os.environ["GITHUB_REF_NAME"], repository, "release-notes")
        # Only this one role can be pinged: a mention in the notes themselves still pings nobody.
        post(webhook, {
            "content": f"<@&{RELEASE_NOTES_ROLE}>",
            "allowed_mentions": {"roles": [RELEASE_NOTES_ROLE]},
            "embeds": [embed],
        }, args.dry_run)


if __name__ == "__main__":
    main()
