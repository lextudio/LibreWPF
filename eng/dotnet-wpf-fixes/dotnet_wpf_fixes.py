#!/usr/bin/env python3
"""Watch dotnet/wpf for fixes that this repository does not have yet.

ledger.json holds a decision, with its reason, for every commit and every approved pull request.
`check` reports what has no decision, and decisions whose pull request changed since.
`update` records the current state after the decisions were made. See README.md.
"""
import argparse
import json
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
LEDGER = HERE / "ledger.json"
OPEN = HERE / "open-pull-requests.txt"
REPOSITORY = "dotnet/wpf"
PRODUCT = "src/Microsoft.DotNet.Wpf/src/"

COMMIT_STATES = {"ported", "waiting", "not-built", "not-needed"}
PULL_STATES = {"ported", "not-selected"}
BOTS = {"dotnet-maestro", "dotnet-maestro[bot]", "dotnet-bot", "github-actions", "github-actions[bot]",
        "dotnet-oneloc-localization"}
REVIEWERS = {"OWNER", "MEMBER", "COLLABORATOR", "CONTRIBUTOR"}

PULLS = """query($owner:String!,$name:String!,$after:String){repository(owner:$owner,name:$name){
pullRequests(states:OPEN,first:25,after:$after,orderBy:{field:CREATED_AT,direction:DESC}){
pageInfo{hasNextPage endCursor} nodes{number title isDraft headRefOid author{login}
reviews(last:100,states:[APPROVED,CHANGES_REQUESTED,DISMISSED]){nodes{state authorAssociation author{login}}}}}}}"""


class WatchError(Exception):
    """The comparison could not be made, which is not the same as finding nothing new."""


# ---------------------------------------------------------------- GitHub

def gh(*arguments):
    for attempt in range(4):
        run = subprocess.run(["gh", "api", *arguments], capture_output=True, encoding="utf-8")
        if run.returncode == 0:
            return json.loads(run.stdout)
        # The server answers a large query with 502 now and then.
        time.sleep(2 * attempt + 1)
    raise WatchError(f"gh api {arguments[0]}: {run.stderr.strip()[:300]}")


def new_commits(branch, since):
    """The commits of a branch after `since`, oldest first."""
    commits, page = [], 1
    while True:
        answer = gh(f"repos/{REPOSITORY}/compare/{since}...{branch}?per_page=100&page={page}")
        if answer["status"] not in ("ahead", "identical"):
            raise WatchError(f"{branch} no longer contains {since}: it was rewritten")
        commits += answer["commits"]
        if len(commits) >= answer["total_commits"] or not answer["commits"]:
            break
        page += 1
    if len(commits) != answer["total_commits"]:
        raise WatchError(f"{branch}: {len(commits)} of {answer['total_commits']} commits received")
    return [{"sha": c["sha"], "title": c["commit"]["message"].split("\n")[0],
             "author": (c.get("author") or {}).get("login") or c["commit"]["author"]["name"]} for c in commits]


def changes_product(sha):
    page = 1
    while True:
        files = gh(f"repos/{REPOSITORY}/commits/{sha}?per_page=100&page={page}").get("files", [])
        if any(f["filename"].startswith(PRODUCT) for f in files):
            return True
        if len(files) < 100:
            return False
        page += 1


def approvals(pull):
    """Who approves the pull request now: the last verdict of each reviewer that dotnet/wpf knows."""
    author = (pull["author"] or {}).get("login")
    last = {}
    for review in pull["reviews"]["nodes"]:
        login = (review["author"] or {}).get("login")
        if login and login != author and login not in BOTS and review["authorAssociation"] in REVIEWERS:
            last[login] = review["state"]
    if "CHANGES_REQUESTED" in last.values():
        return []
    return sorted(login for login, state in last.items() if state == "APPROVED")


def open_pulls():
    pulls, after = {}, None
    owner, name = REPOSITORY.split("/")
    while True:
        arguments = ["graphql", "-f", "query=" + PULLS, "-f", "owner=" + owner, "-f", "name=" + name]
        answer = gh(*arguments, *(["-f", "after=" + after] if after else []))["data"]["repository"]["pullRequests"]
        for pull in answer["nodes"]:
            author = (pull["author"] or {}).get("login") or "ghost"
            if author not in BOTS:
                pulls[str(pull["number"])] = {"title": pull["title"].strip(), "author": author, "draft": pull["isDraft"],
                                              "head": pull["headRefOid"], "approvals": approvals(pull)}
        if not answer["pageInfo"]["hasNextPage"]:
            return pulls
        after = answer["pageInfo"]["endCursor"]


def pull_state(number):
    answer = gh(f"repos/{REPOSITORY}/pulls/{number}")
    return "merged" if answer["merged"] else answer["state"]


# ---------------------------------------------------------------- the ledger

def problems(ledger):
    """Entries that a reader could not use."""
    found = []
    for kind, states in (("commits", COMMIT_STATES), ("pullRequests", PULL_STATES)):
        for key, entry in ledger[kind].items():
            where = f"{kind} {key}"
            if entry.get("state") not in states:
                found.append(f"{where}: state must be one of {', '.join(sorted(states))}")
            if not entry.get("title"):
                found.append(f"{where}: no title")
            if not entry.get("reason"):
                found.append(f"{where}: no reason")
            if kind == "commits" and len(key) != 40:
                found.append(f"{where}: use the full commit hash")
            if kind == "pullRequests" and len(entry.get("head", "")) != 40:
                found.append(f"{where}: no head commit")
    return found


def undecided_commits(ledger, commits, product=changes_product):
    return [c for c in commits
            if c["sha"] not in ledger["commits"] and c["author"] not in BOTS and product(c["sha"])]


def compare_pulls(ledger, pulls, state=pull_state):
    """What asks for a decision, as (heading, number, text)."""
    report = []
    known = ledger["pullRequests"]
    for number, pull in pulls.items():
        entry = known.get(number)
        approved = bool(pull["approvals"]) and not pull["draft"]
        who = ", ".join(pull["approvals"])
        if entry is None:
            if approved:
                report.append(("Approved, no decision yet", number, f"{pull['title']} (approved by {who})"))
        elif entry["head"] != pull["head"]:
            # What was not selected matters again only when somebody approves the new code.
            if entry["state"] == "ported" or approved:
                report.append(("Changed since the decision", number, f"{pull['title']} ({entry['state']})"))
        elif entry["state"] == "not-selected" and approved and set(pull["approvals"]) - set(entry.get("approvals", [])):
            report.append(("Approved by more reviewers since the decision", number, f"{pull['title']} ({who})"))
    for number, entry in known.items():
        if number not in pulls and entry["state"] == "ported" and "closed" not in entry:
            report.append(("Ported here and no longer open", number, f"{entry['title']} ({state(number)})"))
    return report


def listing(ledger, pulls):
    lines = ["# Every open pull request of dotnet/wpf at the last update. Written by dotnet_wpf_fixes.py."]
    for number, pull in sorted(pulls.items(), key=lambda item: -int(item[0])):
        entry = ledger["pullRequests"].get(number)
        if entry:
            verdict = entry["state"]
        elif pull["draft"]:
            verdict = "not selected: draft"
        elif not pull["approvals"]:
            verdict = "not selected: not approved"
        else:
            verdict = "no decision"
        lines.append(f"{number} | {verdict} | {pull['title']}")
    return "\n".join(lines) + "\n"


# ---------------------------------------------------------------- commands

def inspect(ledger):
    tips, sections = {}, {}
    for branch, since in ledger["reviewedThrough"].items():
        commits = new_commits(branch, since)
        tips[branch] = commits[-1]["sha"] if commits else since
        for c in undecided_commits(ledger, commits):
            sections.setdefault(f"New commits on {branch}", []).append(
                f"[`{c['sha'][:9]}`](https://github.com/{REPOSITORY}/commit/{c['sha']}) {c['title']}")
    pulls = open_pulls()
    if len(pulls) < 20:
        raise WatchError(f"only {len(pulls)} open pull requests received")
    for heading, number, text in compare_pulls(ledger, pulls):
        sections.setdefault(heading, []).append(f"[#{number}](https://github.com/{REPOSITORY}/pull/{number}) {text}")
    return tips, pulls, sections


def markdown(sections):
    if not sections:
        return "Nothing in dotnet/wpf waits for a decision.\n"
    parts = ["dotnet/wpf has changes without a decision in `eng/dotnet-wpf-fixes/ledger.json`.\n"]
    for heading, items in sections.items():
        parts.append(f"## {heading}\n\n" + "\n".join("- " + item for item in items) + "\n")
    return "\n".join(parts)


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=["check", "update"])
    parser.add_argument("--offline", action="store_true", help="only check that the ledger is complete")
    parser.add_argument("--report", type=Path, help="also write the report to this file")
    options = parser.parse_args(arguments)

    ledger = json.loads(LEDGER.read_text(encoding="utf-8"))
    found = problems(ledger)
    if found:
        print("\n".join(found), file=sys.stderr)
        return 2
    if options.offline:
        return 0
    try:
        tips, pulls, sections = inspect(ledger)
    except WatchError as error:
        print(f"error: {error}", file=sys.stderr)
        return 2

    report = markdown(sections)
    print(report)
    if options.report:
        options.report.write_text(report, encoding="utf-8")
    if options.command == "update":
        if sections:
            print("Not updated: decide the above in ledger.json first.", file=sys.stderr)
            return 1
        ledger["reviewedThrough"] = tips
        LEDGER.write_text(json.dumps(ledger, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        OPEN.write_text(listing(ledger, pulls), encoding="utf-8")
    return 1 if sections else 0


if __name__ == "__main__":
    sys.exit(main())
