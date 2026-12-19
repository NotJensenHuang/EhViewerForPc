"""生成带日文注音和密排对白的合成页，核对 OcrBenchmark 交给翻译的区域。"""
import argparse
import json
import os
from collections import Counter
from pathlib import Path

from benchmark import normalized

FONTS = ("YuGothM.ttc", "meiryo.ttc", "msmincho.ttc")
HORIZONTAL = ("明日は晴れるかな？", "突然の雨に気をつけて！", "少し休んでいこうよ。", "駅前で待ち合わせよう。")
VERTICAL = ("続きは明日ね", "扉を開けないで", "明日は来られるの", "待っていてくれる")
RUBY = ("東京駅までお願いします", "友達と遊びたい")
COLUMNS = ("今夜は月が綺麗", "一緒に見ようよ", "まだ間に合うよ")
ROWS = ("帰り道に本屋に寄ろう", "欲しい本があるんだ！")
OTHER = ("本当の気持ちを教えて", "えっ……そうなの！？", "遠くに見える星")


def generate(directory):
    from PIL import Image, ImageDraw, ImageFont

    directory.mkdir(parents=True, exist_ok=True)
    for page, name in enumerate(FONTS):
        image = Image.new("RGB", (3360, 2880), "white")
        drawing = ImageDraw.Draw(image)

        def line(x, y, text, size, vertical=False, ink="#151515"):
            font = ImageFont.truetype(str(Path(os.environ["WINDIR"]) / "Fonts" / name), size * 3)
            for i, item in enumerate(text if vertical else [text]):
                drawing.text((x * 3, (y + i * (size + 1)) * 3), item, font=font, anchor="lt", fill=ink)

        for i, size in enumerate((10, 12, 15, 19)):
            line(50, 55 + i * 82, HORIZONTAL[i], size)
            line(1050 - i * 120, 45, VERTICAL[i], size, True)
        line(380, 98, RUBY[0], 25)
        line(380, 85, "とうきょうえき", 10)
        line(1040, 410, RUBY[1], 29, True)
        line(1072, 410, "ともだち", 13, True)
        for i, text in enumerate(COLUMNS):
            line(797 - 27 * i, 405, text, 24, True)
        for i, text in enumerate(ROWS):
            line(95, 505 + 24 * i, text, 21)
        line(80, 803, OTHER[0], 17, ink="#999999")
        line(422, 731, OTHER[1], 24)
        line(925, 647, OTHER[2], 13, True, "#767676")
        image.resize((1120, 960), Image.Resampling.LANCZOS).save(directory / f"{page}.png")


def score(path):
    # 每页各句唯一。按正文逐句匹配，不计位置或顺序；额外框、漏字和错字都列出供复核。
    truth = Counter(map(normalized, (*HORIZONTAL, *VERTICAL, *RUBY, "".join(COLUMNS), "\n".join(ROWS), *OTHER)))
    seen = set()
    for row in path.read_text(encoding="utf-8-sig").splitlines():
        output = json.loads(row)
        page = output["File"]
        if page in seen:
            raise ValueError(f"重复页 {page}")
        seen.add(page)
        observed = Counter(normalized(item["Text"]) for item in output["Result"]["Regions"])
        print(page, "准确", sum((observed & truth).values()), "共", sum(truth.values()),
              "未匹配真值", list((truth - observed).elements()), "未匹配输出", list((observed - truth).elements()))
    if seen != {f"{i}.png" for i in range(len(FONTS))}:
        raise ValueError("请单独提供该组合成页的完整结果。")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("generate", "score"))
    parser.add_argument("path", type=Path, help="生成目录或 OcrBenchmark 的 JSONL 输出")
    options = parser.parse_args()
    (generate if options.action == "generate" else score)(options.path)
