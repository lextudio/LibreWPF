import json
import unittest

import dotnet_wpf_fixes as tool

HEAD, OTHER = "a" * 40, "b" * 40


def pull(**values):
    return {"title": "T", "author": "x", "draft": False, "head": HEAD, "approvals": []} | values


def entry(**values):
    return {"state": "not-selected", "title": "T", "reason": "R", "head": HEAD, "approvals": []} | values


def compare(entries, pulls):
    return [(h, n) for h, n, _ in tool.compare_pulls({"pullRequests": entries}, pulls, state=lambda n: "merged")]


def review(login, state, association="MEMBER"):
    return {"author": {"login": login}, "state": state, "authorAssociation": association}


class Pulls(unittest.TestCase):
    def test_without_approval_nothing_is_reported(self):
        self.assertEqual([], compare({}, {"1": pull()}))
        self.assertEqual([], compare({}, {"1": pull(draft=True, approvals=["m"])}))

    def test_an_approved_one_needs_a_decision(self):
        self.assertEqual([("Approved, no decision yet", "1")], compare({}, {"1": pull(approvals=["m"])}))

    def test_a_decision_holds_until_something_changes(self):
        self.assertEqual([], compare({"1": entry(approvals=["m"])}, {"1": pull(approvals=["m"])}))
        self.assertEqual([], compare({"1": entry()}, {"1": pull(head=OTHER)}))
        self.assertEqual([("Approved by more reviewers since the decision", "1")],
                         compare({"1": entry(approvals=["m"])}, {"1": pull(approvals=["m", "n"])}))
        self.assertEqual([("Changed since the decision", "1")],
                         compare({"1": entry()}, {"1": pull(head=OTHER, approvals=["m"])}))

    def test_a_ported_one_is_followed(self):
        self.assertEqual([("Changed since the decision", "1")],
                         compare({"1": entry(state="ported")}, {"1": pull(head=OTHER)}))
        self.assertEqual([("Ported here and no longer open", "1")], compare({"1": entry(state="ported")}, {}))
        self.assertEqual([], compare({"1": entry(state="ported", closed="merged, the same code")}, {}))
        self.assertEqual([], compare({"1": entry()}, {}))


class Approvals(unittest.TestCase):
    def names(self, *reviews):
        return tool.approvals({"author": {"login": "author"}, "reviews": {"nodes": list(reviews)}})

    def test_only_known_reviewers_count(self):
        self.assertEqual(["m"], self.names(review("m", "APPROVED"), review("n", "APPROVED", "NONE"),
                                           review("author", "APPROVED")))

    def test_the_last_verdict_counts(self):
        self.assertEqual([], self.names(review("m", "APPROVED"), review("m", "DISMISSED")))
        self.assertEqual(["m"], self.names(review("m", "CHANGES_REQUESTED"), review("m", "APPROVED")))

    def test_requested_changes_outweigh_an_approval(self):
        self.assertEqual([], self.names(review("m", "APPROVED"), review("n", "CHANGES_REQUESTED")))


class Commits(unittest.TestCase):
    def test_only_undecided_product_changes_are_reported(self):
        commits = [{"sha": s * 40, "title": "T", "author": a}
                   for s, a in (("1", "x"), ("2", "x"), ("3", "dotnet-maestro[bot]"), ("4", "x"))]
        found = tool.undecided_commits({"commits": {"1" * 40: {}}}, commits, product=lambda sha: sha[0] != "4")
        self.assertEqual(["2" * 40], [c["sha"] for c in found])


class Ledger(unittest.TestCase):
    def test_the_ledger_is_complete(self):
        self.assertEqual([], tool.problems(json.loads(tool.LEDGER.read_text(encoding="utf-8"))))

    def test_an_entry_needs_a_reason(self):
        ledger = {"commits": {}, "pullRequests": {"1": entry(reason="")}}
        self.assertEqual(["pullRequests 1: no reason"], tool.problems(ledger))


if __name__ == "__main__":
    unittest.main()
