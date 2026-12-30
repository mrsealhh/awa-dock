"""生成 AwaDock 图标：蓝紫渐变圆角方块 + 工作台窗口线稿 + 三枚彩色窗口点。"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def make(size: int) -> Image.Image:
    s = 4
    n = size * s
    img = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    # 渐变底
    grad = Image.new("RGBA", (n, n))
    gp = grad.load()
    c1, c2, c3 = (79, 143, 247), (124, 108, 242), (176, 109, 240)
    for y in range(n):
        for x in range(n):
            t = (x * 0.55 + y * 0.65) / n
            if t < 0.55:
                c = lerp(c1, c2, t / 0.55)
            else:
                c = lerp(c2, c3, (t - 0.55) / 0.45)
            gp[x, y] = (c[0], c[1], c[2], 255)
    mask = Image.new("L", (n, n), 0)
    md = ImageDraw.Draw(mask)
    r = int(n * 0.225)
    md.rounded_rectangle([0, 0, n - 1, n - 1], radius=r, fill=255)
    img.paste(grad, (0, 0), mask)

    # 高光
    hi = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    hd = ImageDraw.Draw(hi)
    hd.ellipse([int(n * -0.15), int(n * -0.45), int(n * 0.9), int(n * 0.42)], fill=(255, 255, 255, 42))
    hi.putalpha(Image.composite(hi.getchannel("A"), Image.new("L", (n, n), 0), mask))
    img = Image.alpha_composite(img, hi)

    d = ImageDraw.Draw(img)
    w = max(2, int(n * 0.036))
    white = (255, 255, 255, 242)
    soft = (255, 255, 255, 120)
    # 外窗口
    x0, y0, x1, y1 = int(n * 0.17), int(n * 0.22), int(n * 0.83), int(n * 0.79)
    rr = int(n * 0.075)
    d.rounded_rectangle([x0, y0, x1, y1], radius=rr, outline=white, width=w)
    # 顶栏
    ty = int(n * 0.355)
    d.line([x0 + w // 2, ty, x1 - w // 2, ty], fill=white, width=w)
    # 左栏分隔
    lx = int(n * 0.365)
    d.line([lx, ty + w // 2, lx, y1 - w // 2], fill=white, width=w)
    # 三个窗口点
    dot_r = int(n * 0.026)
    for i, (cx, col) in enumerate([(0.245, (255, 255, 255, 235)), (0.32, (255, 255, 255, 235)), (0.395, (255, 255, 255, 235))]):
        px = int(n * cx)
        py = int(n * 0.287)
        # 注意：左上角点在顶栏左侧，第三个点落在分隔线附近，简化放置
    for cx in (0.232, 0.298):
        d.ellipse([int(n * cx) - dot_r, int(n * 0.287) - dot_r, int(n * cx) + dot_r, int(n * 0.287) + dot_r], fill=(255, 255, 255, 240))
    # 右侧浮窗（青色填充）
    fx0, fy0, fx1, fy1 = int(n * 0.44), int(n * 0.44), int(n * 0.755), int(n * 0.70)
    d.rounded_rectangle([fx0, fy0, fx1, fy1], radius=int(n * 0.04), fill=(255, 255, 255, 46), outline=(190, 222, 255, 245), width=max(2, int(n * 0.028)))
    # 浮窗里的小标题线与三行内容
    d.line([fx0 + int(n * 0.045), fy0 + int(n * 0.07), fx1 - int(n * 0.08), fy0 + int(n * 0.07)], fill=(255, 255, 255, 235), width=max(2, int(n * 0.024)))
    d.line([fx0 + int(n * 0.045), fy0 + int(n * 0.125), fx1 - int(n * 0.14), fy0 + int(n * 0.125)], fill=soft, width=max(2, int(n * 0.02)))
    d.line([fx0 + int(n * 0.045), fy0 + int(n * 0.17), fx1 - int(n * 0.22), fy0 + int(n * 0.17)], fill=soft, width=max(2, int(n * 0.02)))
    # 浮窗右下角强调点
    cr = int(n * 0.034)
    ccx, ccy = int(n * 0.742), int(n * 0.742)
    d.ellipse([ccx - cr, ccy - cr, ccx + cr, ccy + cr], fill=(255, 214, 130, 255), outline=(255, 255, 255, 230), width=max(2, int(n * 0.016)))

    return img.resize((size, size), Image.LANCZOS)


ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def main():
    import sys

    assets = ROOT / "assets"
    assets.mkdir(parents=True, exist_ok=True)
    img512 = make(512)
    img512.save(assets / "icon.png")
    img512.resize((256, 256), Image.LANCZOS).save(assets / "icon-256.png")
    img512.save(assets / "app.ico", sizes=[(s, s) for s in ICO_SIZES])

    # 站点 / 文档图标默认不重写，避免改动 favicon/site；需要时显式传 --site。
    if "--site" in sys.argv:
        web = ROOT / "src" / "AwaDock.Browser" / "wwwroot"
        (web / "icons").mkdir(parents=True, exist_ok=True)
        img512.save(web / "favicon.ico", sizes=[(16, 16), (32, 32), (48, 48)])
        img512.resize((192, 192), Image.LANCZOS).save(web / "icons" / "icon-192.png")
        img512.resize((512, 512), Image.LANCZOS).save(web / "icons" / "icon-512.png")
        img512.resize((180, 180), Image.LANCZOS).save(web / "icons" / "apple-touch-icon.png")

        docs = ROOT / "docs" / "assets"
        docs.mkdir(parents=True, exist_ok=True)
        img512.save(docs / "icon.png")
    print("icons written: " + ", ".join(f"{s}x{s}" for s in ICO_SIZES))


if __name__ == "__main__":
    main()
