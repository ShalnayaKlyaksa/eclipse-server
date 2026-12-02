#!/usr/bin/env python3
"""Handle YouTube audio requests from the local Eclipse client."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time


JOB_NAME = re.compile(r"[0-9a-f]{32}\.(request|working|ogg|result|new)\Z")
VIDEO_ID = re.compile(r"[A-Za-z0-9_-]{11}\Z")
MAX_AUDIO_BYTES = 64 * 1024 * 1024
DOWNLOAD_TIMEOUT = 180
JOB_TTL = 300


def default_data_dir():
    if sys.platform == "win32":
        base = Path(os.environ["APPDATA"])
    elif sys.platform == "darwin":
        base = Path.home() / "Library" / "Application Support"
    else:
        base = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local" / "share"))
    return base / "Space Station 14" / "data"


def executable(name):
    # On Windows, accept native executables only. Passing arguments to a batch script can invoke a shell.
    path = shutil.which(name + (".exe" if os.name == "nt" else ""))
    return str(Path(path).resolve()) if path else None


def publish_pulse(queue):
    staging = queue / f"ready.{os.getpid()}"
    try:
        staging.write_text(str(int(time.time())), encoding="ascii")
        staging.replace(queue / "ready")
    except OSError:
        # A concurrent reader can briefly prevent replacement on Windows.
        pass


def read_video(claim):
    if claim.is_symlink() or not claim.is_file() or claim.stat().st_size > 16:
        return None
    with claim.open("rb") as file:
        video = file.read(16).decode("ascii").strip()
    return video if VIDEO_ID.fullmatch(video) else None


def download(queue, claim, stage, tools, video):
    downloader, ffmpeg, js = tools
    args = [
        downloader, "--ignore-config", "--no-plugin-dirs", "--no-cache-dir",
        "--no-playlist", "--no-simulate", "--no-progress", "--no-mtime",
        "--socket-timeout", "10", "--retries", "2",
        "--no-js-runtimes", "--js-runtimes", js,
        "--match-filter", "duration > 0 & duration <= 600 & !is_live",
        "--max-filesize", "32M", "--format", "bestaudio[protocol=https]/bestaudio",
        "--ffmpeg-location", str(Path(ffmpeg).parent),
        "--extract-audio", "--audio-format", "vorbis", "--audio-quality", "5",
        "--postprocessor-args", "ExtractAudio+ffmpeg_o:-ac 2 -ar 48000",
        "--output", str(stage / "track.%(ext)s"),
        "--print-to-file", "after_move:%(title)j", str(stage / "title.json"),
        "--", f"https://www.youtube.com/watch?v={video}",
    ]
    deadline = time.monotonic() + DOWNLOAD_TIMEOUT
    with (stage / "download.log").open("wb") as log, subprocess.Popen(
        args, cwd=stage, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    ) as process:
        while process.poll() is None:
            publish_pulse(queue)
            if not claim.exists() or time.monotonic() >= deadline:
                process.kill()
                return False
            time.sleep(0.5)

    if process.returncode:
        with (stage / "download.log").open("rb") as log:
            log.seek(max(0, log.seek(0, os.SEEK_END) - 2048))
            print(log.read().decode("utf-8", errors="replace").strip(), file=sys.stderr, flush=True)
    return process.returncode == 0


def handle(queue, request, tools):
    claim = request.with_suffix(".working")
    try:
        if time.time() - request.stat().st_mtime > JOB_TTL:
            request.unlink(missing_ok=True)
            return
        request.rename(claim)
    except OSError:
        return

    with tempfile.TemporaryDirectory(dir=queue, ignore_cleanup_errors=True) as temporary:
        stage = Path(temporary)
        status = "failed"
        title = ""
        try:
            video = read_video(claim)
            if video and download(queue, claim, stage, tools, video):
                track = stage / "track.ogg"
                if track.is_file() and 12 <= track.stat().st_size <= MAX_AUDIO_BYTES and claim.exists():
                    try:
                        with (stage / "title.json").open(encoding="utf-8") as file:
                            value = json.loads(file.readline(4096))
                        if isinstance(value, str):
                            title = " ".join(value.split())[:80]
                    except (OSError, ValueError):
                        pass
                    track.replace(claim.with_suffix(".ogg"))
                    status = "ok"
        except (OSError, UnicodeError) as error:
            print(f"Import failed: {error}", file=sys.stderr, flush=True)

        if claim.exists():
            result = stage / "result"
            result.write_text(f"{status}\n{title}\n", encoding="utf-8")
            result.replace(claim.with_suffix(".result"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data-dir", type=Path, default=default_data_dir(), help="client user data directory")
    opts = parser.parse_args()
    downloader = executable("yt-dlp")
    ffmpeg = executable("ffmpeg")
    deno = executable("deno")
    node = executable("node")
    if not downloader or not ffmpeg or not executable("ffprobe") or not (deno or node):
        parser.error("install yt-dlp with EJS, FFmpeg (ffmpeg and ffprobe), and Deno or Node.js")

    queue = (opts.data_dir / "PdaYouTube").resolve()
    queue.mkdir(parents=True, exist_ok=True)
    js = f"deno:{deno}" if deno else f"node:{node}"
    tools = (downloader, ffmpeg, js)
    print(f"Listening in {queue}", flush=True)
    try:
        while True:
            publish_pulse(queue)
            cutoff = time.time() - JOB_TTL
            for path in queue.iterdir():
                if not JOB_NAME.fullmatch(path.name):
                    continue
                try:
                    if path.stat().st_mtime < cutoff:
                        path.unlink(missing_ok=True)
                    elif path.suffix == ".request":
                        handle(queue, path, tools)
                except OSError as error:
                    print(f"Could not process {path.name}: {error}", file=sys.stderr, flush=True)
            time.sleep(0.5)
    except KeyboardInterrupt:
        pass
    finally:
        (queue / f"ready.{os.getpid()}").unlink(missing_ok=True)


if __name__ == "__main__":
    main()
