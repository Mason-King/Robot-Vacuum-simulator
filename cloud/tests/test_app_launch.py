"""Opening a finished campaign in the simulator (vacuumctl local / run / fetch, then RobotVacuum.exe -openResults).

The app's side (ResultsLaunch.cs, CampaignImport.cs) is C#; CampaignImportTests checks it reads the folder in place.
"""

import os
import tempfile
import unittest
from unittest import mock

from vacuumctl import app_launch
from vacuumctl import __main__ as cli

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..")
RESULTS_LAUNCH = os.path.join(ROOT, "Robot vacuum simulator", "Assets", "Scripts", "LevelEditor", "ResultsLaunch.cs")


class AppLaunchTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = os.path.join(self.temp.name, "local-results", "camp-1")
        self.app = self.file("RobotVacuum.exe")
        self.started = []
        self.said = []

    def file(self, name):
        path = os.path.join(self.temp.name, name)
        with open(path, "w", encoding="utf-8") as handle:
            handle.write("")
        return path

    def offer(self, mode, answer=None, interactive=True, **kwargs):
        def read(prompt):
            if answer is EOFError:
                raise EOFError
            return answer
        kwargs.setdefault("app", self.app)
        return app_launch.offer(self.folder, mode, is_interactive=interactive, read=read,
                                start=lambda app, folder: self.started.append((app, folder)), out=self.said.append, **kwargs)

    # ------------------------------------------------------------ asking

    def test_saying_yes_or_just_enter_opens_the_folder_in_the_app(self):
        for answer in ("", "y", "Yes "):
            self.started.clear()
            self.assertTrue(self.offer(app_launch.ASK, answer))
            self.assertEqual([(os.path.abspath(self.app), self.folder)], self.started)

    def test_saying_no_doesnt(self):
        for answer in ("n", "no", EOFError):
            self.assertFalse(self.offer(app_launch.ASK, answer))
        self.assertEqual([], self.started)
        self.assertIn("Import results", self.said[-1])

    def test_open_app_doesnt_ask(self):
        def never(prompt):
            raise AssertionError("asked")
        self.assertTrue(app_launch.offer(self.folder, app_launch.ALWAYS, self.app, is_interactive=False, read=never,
                                         start=lambda app, folder: self.started.append(folder), out=self.said.append))
        self.assertEqual([self.folder], self.started)

    def test_no_app_doesnt_ask_or_open(self):
        self.assertFalse(self.offer(app_launch.NEVER, "y"))
        self.assertEqual([], self.started)
        self.assertEqual([], self.said)

    def test_a_script_or_ci_run_isnt_asked(self):
        self.assertFalse(self.offer(app_launch.ASK, "y", interactive=False))
        self.assertEqual([], self.started)
        self.assertIn("-openResults", self.said[-1], "says how to open them instead")

    def test_a_missing_app_is_a_message_not_a_failure(self):
        missing = os.path.join(self.temp.name, "nope.exe")
        self.assertFalse(self.offer(app_launch.ALWAYS, app=missing))
        self.assertIn("--app not found", self.said[-1])
        self.assertEqual([], self.started)

    def test_an_app_that_wont_start_is_a_message_not_a_failure(self):
        def broken(app, folder):
            raise OSError("access denied")
        self.assertFalse(app_launch.offer(self.folder, app_launch.ALWAYS, self.app, start=broken, out=self.said.append))
        self.assertIn("access denied", self.said[-1])

    # ------------------------------------------------------------ which app

    def test_the_app_is_app_then_the_local_exe_then_the_environment_then_the_repo_build(self):
        exe, env_app = self.file("Local.exe"), self.file("FromEnv.exe")
        with mock.patch.object(app_launch, "REPO_BUILD", self.app):
            self.assertEqual(os.path.abspath(env_app), app_launch.find_app(env_app, exe, {})[0])
            self.assertEqual(os.path.abspath(exe), app_launch.find_app(None, exe, {"VACUUMCTL_APP": env_app})[0])
            self.assertEqual(os.path.abspath(env_app), app_launch.find_app(None, None, {"VACUUMCTL_APP": env_app})[0])
            self.assertEqual(os.path.abspath(self.app), app_launch.find_app(None, None, {})[0])
        with mock.patch.object(app_launch, "REPO_BUILD", os.path.join(self.temp.name, "missing.exe")):
            path, problem = app_launch.find_app(None, None, {})
            self.assertIsNone(path)
            self.assertIn("--app", problem)

    def test_a_server_build_has_no_window_so_the_desktop_app_opens_instead(self):
        server = self.file("RobotVacuumServer.x86_64")
        with mock.patch.object(app_launch, "REPO_BUILD", self.app):
            self.assertEqual(os.path.abspath(self.app), app_launch.find_app(None, server, {})[0])

    def test_the_command_matches_the_apps_flag(self):
        self.assertEqual([self.app, "-openResults", os.path.abspath(self.folder)], app_launch.command(self.app, self.folder))
        with open(RESULTS_LAUNCH, encoding="utf-8-sig") as handle:
            self.assertIn(f'Flag = "{app_launch.FLAG}"', handle.read())

    def test_the_default_build_is_the_repos_windows_build(self):
        self.assertTrue(app_launch.REPO_BUILD.endswith(os.path.join("Robot vacuum simulator", "Builds", "Windows", "RobotVacuum.exe")))
        self.assertEqual(os.path.abspath(ROOT), os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(app_launch.REPO_BUILD)))))

    def test_only_a_terminal_is_interactive(self):
        tty, pipe = mock.Mock(isatty=lambda: True), mock.Mock(isatty=lambda: False)
        self.assertTrue(app_launch.interactive(tty, tty))
        self.assertFalse(app_launch.interactive(pipe, tty))
        self.assertFalse(app_launch.interactive(tty, pipe))

    # ------------------------------------------------------------ the commands

    def test_local_offers_the_campaign_folder_with_its_own_exe(self):
        results = {"campaignId": "camp-1", "totals": {"missingRuns": 0}}
        with mock.patch("vacuumctl.local.run_local", return_value=results), \
                mock.patch.object(app_launch, "offer") as offer:
            self.assertEqual(0, cli.main(["local", "c.json", "--exe", "sim.exe", "--out", self.temp.name, "--open-app"]))
        offer.assert_called_once_with(os.path.abspath(os.path.join(self.temp.name, "camp-1")), app_launch.ALWAYS, None,
                                      exe="sim.exe")

    def test_local_asks_by_default_and_no_app_turns_it_off(self):
        results = {"campaignId": "camp-1", "totals": {"missingRuns": 0}}
        for flags, mode in (([], app_launch.ASK), (["--no-app"], app_launch.NEVER)):
            with mock.patch("vacuumctl.local.run_local", return_value=results), \
                    mock.patch.object(app_launch, "offer") as offer:
                cli.main(["local", "c.json", "--exe", "sim.exe"] + flags)
            self.assertEqual(mode, offer.call_args[0][1])

    def test_open_opens_an_earlier_campaign_without_asking(self):
        os.makedirs(self.folder)
        results = os.path.join(self.folder, "campaign_results.json")
        with open(results, "w", encoding="utf-8") as handle:
            handle.write("{}")
        for target in (self.folder, results):
            with mock.patch.object(app_launch, "offer", return_value=True) as offer:
                self.assertEqual(0, cli.main(["open", target, "--app", self.app]))
            offer.assert_called_once_with(self.folder, app_launch.ALWAYS, self.app)

    def test_open_refuses_a_folder_without_results(self):
        with mock.patch.object(app_launch, "offer") as offer, mock.patch("sys.stderr"):
            self.assertEqual(2, cli.main(["open", self.temp.name]))
        offer.assert_not_called()

    def test_open_app_and_no_app_cant_both_be_given(self):
        for command in (["local", "c.json", "--exe", "x"], ["run", "c.json"], ["fetch", "camp-1"]):
            with self.assertRaises(SystemExit), mock.patch("sys.stderr"):
                cli.main(command + ["--open-app", "--no-app"])


if __name__ == "__main__":
    unittest.main()
