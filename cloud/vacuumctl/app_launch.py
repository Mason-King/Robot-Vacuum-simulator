"""Opening a finished campaign in the simulator.

When `local`, `run` or `fetch` finishes, vacuumctl asks whether to open the results in the simulator. Saying yes
starts the desktop app as `RobotVacuum.exe -openResults <campaign folder>`: the app reads the campaign where it is
(nothing is copied) and opens it in Analysis, the same as Analysis > Import results.

  --open-app   open it without asking
  --no-app     don't ask, don't open
  --app PATH   the desktop app to open (default: the --exe of `local`, then $VACUUMCTL_APP, then this repository's
               Windows build at "Robot vacuum simulator/Builds/Windows/RobotVacuum.exe")

Nothing is asked when vacuumctl isn't run from a terminal (scripts, CI, the simulator itself).
"""

import os
import subprocess
import sys

FLAG = "-openResults"
ENVIRONMENT_VARIABLE = "VACUUMCTL_APP"
REPO_BUILD = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..",
                                           "Robot vacuum simulator", "Builds", "Windows", "RobotVacuum.exe"))

ASK, ALWAYS, NEVER = "ask", "always", "never"


def add_arguments(parser):
    """--open-app / --no-app / --app for a command that finishes with campaign results."""
    choice = parser.add_mutually_exclusive_group()
    choice.add_argument("--open-app", dest="open_app", action="store_const", const=ALWAYS, default=ASK,
                        help="open the results in the simulator when done, without asking")
    choice.add_argument("--no-app", dest="open_app", action="store_const", const=NEVER,
                        help="don't offer to open the results in the simulator")
    parser.add_argument("--app", help="the simulator desktop app to open the results in (default: the --exe of local, "
                                      f"then ${ENVIRONMENT_VARIABLE}, then this repository's Windows build)")


def can_show_a_window(path):
    """A server build (RobotVacuumServer.x86_64) has no graphics; the desktop app does."""
    return bool(path) and "server" not in os.path.basename(path).lower()


def find_app(app=None, exe=None, environ=None):
    """The desktop app to open: --app, then the `local` run's own executable, then $VACUUMCTL_APP, then the repo's build.
    Returns (path or None, why not)."""
    environ = os.environ if environ is None else environ
    if app:
        return (os.path.abspath(app), None) if os.path.isfile(app) else (None, f"--app not found: {app}")
    for candidate in (exe, environ.get(ENVIRONMENT_VARIABLE), REPO_BUILD):
        if candidate and os.path.isfile(candidate) and can_show_a_window(candidate):
            return os.path.abspath(candidate), None
    return None, ("no simulator app found: pass --app with the path to RobotVacuum.exe "
                  f"(or set {ENVIRONMENT_VARIABLE})")


def command(app, folder):
    return [app, FLAG, os.path.abspath(folder)]


def interactive(stdin=None, stdout=None):
    stdin = stdin or sys.stdin
    stdout = stdout or sys.stdout
    try:
        return stdin.isatty() and stdout.isatty()
    except (AttributeError, ValueError):
        return False


def ask(prompt="Open these results in the simulator? [Y/n] ", read=input):
    try:
        answer = read(prompt)
    except (EOFError, KeyboardInterrupt):
        print()
        return False
    return answer.strip().lower() in ("", "y", "yes")


def launch(app, folder):
    """Starts the app on its own: closing this terminal doesn't close it, and vacuumctl doesn't wait for it."""
    kwargs = dict(cwd=os.path.dirname(app), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                  stderr=subprocess.DEVNULL, close_fds=True)
    if os.name == "nt":
        kwargs["creationflags"] = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP
    else:
        kwargs["start_new_session"] = True
    return subprocess.Popen(command(app, folder), **kwargs)


def offer(folder, mode=ASK, app=None, exe=None, is_interactive=None, read=input, start=launch, out=print):
    """At the end of a batch: asks, or with --open-app just opens, the results in the simulator. Returns True if it
    started the app. Never fails the batch: a missing app is a message, not an error."""
    if mode == NEVER:
        return False
    if mode == ASK and not (interactive() if is_interactive is None else is_interactive):
        out(f"To see these results in the simulator: Analysis > Import results, or open the simulator with "
            f"{FLAG} \"{os.path.abspath(folder)}\".")
        return False

    path, problem = find_app(app, exe)
    if path is None:
        out(f"Not opening the results in the simulator: {problem}. In the simulator, use Analysis > Import results.")
        return False
    if mode == ASK and not ask(read=read):
        out("In the simulator, Analysis > Import results opens them later.")
        return False
    try:
        start(path, folder)
    except OSError as error:
        out(f"Could not start the simulator ({path}): {error}. In the simulator, use Analysis > Import results.")
        return False
    out(f"Opening the results in the simulator ({os.path.basename(path)}). Large campaigns take a minute to read.")
    return True
