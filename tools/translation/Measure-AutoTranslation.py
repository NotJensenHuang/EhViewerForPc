"""生成独立的合成漫画页，通过常驻工作进程测量 OCR 与翻译，不使用阅读器页面缓存。"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import time

from PIL import Image, ImageDraw, ImageFont


CASES = {
    "vertical": ["今日はいい天気ですね", "散歩に行きましょう"],
    "jp": ["おはようございます", "今日はいい天気ですね"],
    "zh": ["你在做什么？", "我们回家吧！"],
    "mix": ["你在做什么？", "おはようございます"],
    "repeat": ["ありがとう！"] * 3,
    "blank": [],
    "single": ["おはようございます"],
}


def generate(directory):
    fonts = Path(os.environ["SystemRoot"]) / "Fonts"
    jp = ImageFont.truetype(str(fonts / "meiryo.ttc"), 48)
    zh = ImageFont.truetype(str(fonts / "msyh.ttc"), 48)
    for name, lines in CASES.items():
        image = Image.new("RGB", (960, 1120), "#eeeeee")
        draw = ImageDraw.Draw(image)
        for i, text in enumerate(lines):
            if name == "vertical":
                x = 690 - 420 * i
                draw.ellipse((x - 120, 150, x + 120, 970), fill="white", outline="black", width=3)
                for k, char in enumerate(text):
                    draw.text((x, 300 + 50 * k), char, fill="black", anchor="mm", font=jp)
            else:
                y = 200 + 330 * i
                draw.ellipse((110, y - 121, 850, y + 121), fill="white", outline="black", width=3)
                draw.text((480, y), text, fill="black", anchor="mm", font=zh if text[0] in "你我" else jp)
        image.save(directory / (name + ".png"))


def run(app, baseline, args, pages, sequence, results):
    native = app.parent / "manga-native"
    command = [app, "--data-dir", args.out / "data", "--manga-translation-worker", "--session",
               args.models, native, "jmanga-fast-v1", "zh-CN"]
    label = "base" if baseline else "auto"
    with (args.out / f"{label}-{sequence}.log").open("wb") as errors:
        with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errors,
                              text=True, encoding="utf-8", creationflags=subprocess.CREATE_NO_WINDOW,
                              env={**os.environ, "EHVIEWER_MANGA_TRANSLATION_TIMINGS": "1"}) as worker:
            try:
                for i, name in enumerate(pages):
                    page = args.out / (name + ".png")
                    # 与 MangaTranslationWorker.PageMode 的无前页语境三种格式对应。
                    mode = "0" if baseline else ("0d" if args.defer else "0a")
                    request = f"{page}\t{'1' * 32}\t{i + 1}\t{mode}"
                    start = time.perf_counter()
                    print(request, file=worker.stdin, flush=True)
                    while True:
                        frame = worker.stdout.readline().strip()
                        if not frame.startswith("p "):
                            break
                    if not frame.startswith("0 "):
                        raise RuntimeError(f"{label} {name}: {frame!r}, see {errors.name}")
                    response = json.loads(frame[2:])
                    ms = round((time.perf_counter() - start) * 1000)
                    row = [label, sequence, i, name, ms, response]
                    print(json.dumps(row, ensure_ascii=False), file=results, flush=True)
                    print(label, sequence, name, ms, flush=True)
            finally:
                worker.stdin.close()
                try:
                    worker.wait(timeout=30)
                except subprocess.TimeoutExpired:
                    worker.kill()
                    raise
            if worker.returncode:
                raise RuntimeError(f"{label}: {worker.returncode}")


def main():
    parser = argparse.ArgumentParser()
    for option in ("baseline", "app", "models", "out"):
        parser.add_argument("--" + option, type=Path, required=option != "baseline")
    parser.add_argument("--cold", action="store_true", help="每个样本启动独立工作进程，交替两版本")
    parser.add_argument("--defer", action="store_true", help="模拟明确非日语提示，新版推迟预热")
    parser.add_argument("--rounds", type=int, default=4)
    args = parser.parse_args()
    if args.rounds < 1:
        parser.error("rounds 必须为正数")
    args.out = args.out.resolve()
    args.models = args.models.resolve()
    args.out.mkdir(parents=True, exist_ok=False)
    generate(args.out)
    builds = [(args.app.resolve(), False)]
    if args.baseline:
        builds.insert(0, (args.baseline.resolve(), True))
    with (args.out / "results.jsonl").open("w", encoding="utf-8") as results:
        if args.cold:
            for index in range(args.rounds):
                for case in ("single", "vertical", "zh"):
                    for app, baseline in builds:
                        run(app, baseline, args, [case], f"{index}-{case}", results)
                builds.reverse()
        else:
            for app, baseline in builds:
                run(app, baseline, args, list(CASES)[:6] * args.rounds, "warm", results)


if __name__ == "__main__":
    main()
