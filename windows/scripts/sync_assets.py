#!/usr/bin/env python3
"""
Sync vector flags (141 + globe), Vazirmatn fonts, logo/minab.ico, and all 9 locales
directly from Android source resources into windows/WebUI/assets/ and windows/Assets/.
"""
from __future__ import annotations

import json
import os
import re
import shutil
import struct
import xml.etree.ElementTree as ET
from pathlib import Path

ANDROID_NS = "{http://schemas.android.com/apk/res/android}"
ROOT = Path(__file__).resolve().parents[2]
MAIN_RES = ROOT / "main" / "src" / "main" / "res"
UI_RES = ROOT / "main" / "src" / "ui" / "res"
ASSETS_OUT = ROOT / "windows" / "WebUI" / "assets"
WIN_ASSETS = ROOT / "windows" / "Assets"


def android_color_to_css(val: str | None) -> str | None:
    if not val:
        return None
    v = val.strip()
    if v in ("@android:color/transparent", "transparent"):
        return "none"
    if not v.startswith("#"):
        return v
    if len(v) == 9:  # #AARRGGBB -> #RRGGBBAA
        aa = v[1:3]
        rrggbb = v[3:9]
        if aa.upper() == "FF":
            return "#" + rrggbb
        alpha = round(int(aa, 16) / 255.0, 3)
        r = int(rrggbb[0:2], 16)
        g = int(rrggbb[2:4], 16)
        b = int(rrggbb[4:6], 16)
        return f"rgba({r},{g},{b},{alpha})"
    return v


def convert_vector_xml_to_svg(xml_path: Path) -> str:
    tree = ET.parse(xml_path)
    root = tree.getroot()
    vw = root.attrib.get(f"{ANDROID_NS}viewportWidth", "24")
    vh = root.attrib.get(f"{ANDROID_NS}viewportHeight", "24")

    parts = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {vw} {vh}">']
    for elem in root:
        tag = elem.tag.split("}")[-1]
        if tag != "path":
            continue
        d = elem.attrib.get(f"{ANDROID_NS}pathData", "")
        if not d:
            continue
        fill = android_color_to_css(elem.attrib.get(f"{ANDROID_NS}fillColor"))
        stroke = android_color_to_css(elem.attrib.get(f"{ANDROID_NS}strokeColor"))
        sw = elem.attrib.get(f"{ANDROID_NS}strokeWidth")
        fa = elem.attrib.get(f"{ANDROID_NS}fillAlpha")
        attrs = [f'd="{d}"']
        attrs.append(f'fill="{fill if fill else "none"}"')
        if stroke and stroke != "none":
            attrs.append(f'stroke="{stroke}"')
        if sw:
            attrs.append(f'stroke-width="{sw}"')
        if fa:
            attrs.append(f'fill-opacity="{fa}"')
        parts.append("<path " + " ".join(attrs) + "/>")
    parts.append("</svg>")
    return "".join(parts)


def sync_flags() -> list[str]:
    out_dir = ASSETS_OUT / "flags"
    out_dir.mkdir(parents=True, exist_ok=True)
    codes: list[str] = []
    drawable_dir = UI_RES / "drawable"
    for xml_file in sorted(drawable_dir.glob("flag_*.xml")):
        code = xml_file.stem[len("flag_") :].lower()
        svg = convert_vector_xml_to_svg(xml_file)
        (out_dir / f"{code}.svg").write_text(svg, encoding="utf-8")
        codes.append(code)
    globe_xml = drawable_dir / "minab_flag_globe.xml"
    if globe_xml.exists():
        (out_dir / "globe.svg").write_text(
            convert_vector_xml_to_svg(globe_xml), encoding="utf-8"
        )
    (out_dir / "manifest.json").write_text(
        json.dumps({"codes": codes}, separators=(",", ":")), encoding="utf-8"
    )
    return codes


def sync_fonts() -> None:
    src_font_dir = UI_RES / "font"
    out_dir = ASSETS_OUT / "fonts"
    out_dir.mkdir(parents=True, exist_ok=True)
    for ttf in src_font_dir.glob("*.ttf"):
        shutil.copy2(ttf, out_dir / ttf.name)


def build_ico_from_png(png_bytes: bytes) -> bytes:
    """Create a valid Windows ICO wrapping the PNG payload (supported on Vista+)."""
    # Extract width & height from PNG IHDR chunk (bytes 16..24)
    w = 256
    h = 256
    if len(png_bytes) >= 24 and png_bytes[:8] == b"\x89PNG\r\n\x1a\n":
        pw, ph = struct.unpack(">II", png_bytes[16:24])
        w = 0 if pw >= 256 else pw
        h = 0 if ph >= 256 else ph
    header = struct.pack("<HHH", 0, 1, 1)
    entry = struct.pack("<BBBBHHII", w, h, 0, 0, 1, 32, len(png_bytes), 6 + 16)
    return header + entry + png_bytes


def sync_logo_and_icon() -> None:
    ASSETS_OUT.mkdir(parents=True, exist_ok=True)
    WIN_ASSETS.mkdir(parents=True, exist_ok=True)
    logo_src = MAIN_RES / "drawable" / "ic_logo_bunt.png"
    if not logo_src.exists():
        logo_src = MAIN_RES / "drawable-xxxhdpi" / "ic_logo_toolbar.png"
    png_bytes = logo_src.read_bytes()
    try:
        from PIL import Image
        import io

        im = Image.open(io.BytesIO(png_bytes)).convert("RGBA")
        alpha = im.getchannel("A")
        mask = alpha.point(lambda a: 255 if a > 16 else 0)
        bbox = mask.getbbox()
        if bbox:
            cropped = im.crop(bbox)
            cw, ch = cropped.size
            side = max(cw, ch)
            canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
            canvas.paste(cropped, ((side - cw) // 2, (side - ch) // 2))
            pad = max(4, int(round(256 * 0.03)))
            inner = 256 - pad * 2
            resampling = Image.Resampling.LANCZOS if hasattr(Image, "Resampling") else Image.LANCZOS
            scaled = canvas.resize((inner, inner), resampling)
            out_img = Image.new("RGBA", (256, 256), (0, 0, 0, 0))
            out_img.paste(scaled, (pad, pad))
            buf = io.BytesIO()
            out_img.save(buf, format="PNG")
            png_bytes = buf.getvalue()
    except Exception:
        pass
    (ASSETS_OUT / "logo.png").write_bytes(png_bytes)
    ico_bytes = None
    try:
        from PIL import Image
        import io

        im_ico = Image.open(io.BytesIO(png_bytes)).convert("RGBA")
        ico_buf = io.BytesIO()
        im_ico.save(
            ico_buf,
            format="ICO",
            sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
        )
        ico_bytes = ico_buf.getvalue()
    except Exception:
        ico_bytes = build_ico_from_png(png_bytes)
    (WIN_ASSETS / "minab.ico").write_bytes(ico_bytes)


def clean_android_string(raw: str) -> str:
    s = raw
    # Preserve basic inline HTML formatting (<b>, <br/>) if present while trimming whitespace
    s = s.replace("\\'", "'").replace('\\"', '"').replace("\\n", "\n")
    s = re.sub(r"[ \t]+", " ", s)
    return s.strip()


def inner_xml_text(elem: ET.Element) -> str:
    parts = []
    if elem.text:
        parts.append(elem.text)
    for child in elem:
        parts.append(ET.tostring(child, encoding="unicode"))
    return "".join(parts)


CORE_KEYS = {
    "app",
    "graph",
    "generalsettings",
    "about",
    "faq",
    "openvpn_log",
    "use_logarithmic_scale",
    "last5minutes",
    "avgmin",
    "avghour",
    "data_in",
    "data_out",
    "notenoughdata",
    "defaultvpn",
    "show_log_window",
    "show_log_summary",
    "keep_vpn_connected",
    "keep_vpn_connected_summary",
    "netchange",
    "netchange_summary",
    "encrypt_profiles",
    "encrypt_profiles_summary",
    "use_system_proxy",
    "use_system_proxy_summary",
    "screenoff_title",
    "osslspeedtest",
    "configure_the_vpn",
    "cancel",
    "delete",
    "save",
    "ok",
    "close",
    "profilename",
    "servername",
    "server_list",
    "basic_settings",
}

WIN_EXTRA_EN = {
    "win_admin_banner": "Administrator access is required to create the Wintun VPN adapter — click to relaunch as Admin.",
    "win_relaunch_admin": "Run as Admin",
    "win_route_bypass_title": "Route Bypass (Split Tunneling)",
    "win_route_bypass_summary": "Bypass VPN for LAN, specific IPs, or subnets (e.g. 192.168.0.0/16)",
    "win_route_bypass_hint": "Enter one IP or CIDR per line (bypassed via your normal gateway):",
    "win_start_with_windows": "Start with Windows",
    "win_start_with_windows_summary": "Launch Minab OpenVPN automatically at sign-in",
    "win_minimize_to_tray": "Minimize to System Tray on close",
    "win_minimize_to_tray_summary": "Keep VPN running quietly in the taskbar corner",
    "win_floating_widget": "Floating Desktop Widget",
    "win_floating_widget_summary": "Show compact always-on-top mini orb & live speed card",
    "win_create_shortcut": "Create Desktop Shortcut",
    "win_create_shortcut_summary": "Pin Minab OpenVPN launcher icon on your Desktop",
    "win_shortcut_created": "Desktop shortcut created.",
    "win_openvpn_path_title": "OpenVPN Engine Path",
    "win_openvpn_path_bundled": "Bundled OpenVPN 2.6.23 + Wintun",
    "win_open_data_folder": "Open Data Folder",
    "win_open_data_folder_summary": "Open profiles, backups, and diagnostics storage folder",
    "win_drop_hint": "Drag & drop .ovpn / .zip files here, or click to select",
    "win_drop_admin_hint": "Running as Admin: Explorer drag-drop may be blocked by Windows — click here or pick files below.",
    "win_raw_ovpn": "Generated / Raw .ovpn",
    "win_rename_config": "Rename config",
    "win_edit_ovpn": "Edit config",
    "win_export_ovpn": "Share / Export .ovpn",
    "win_connect_log": "OpenVPN Connection Log",
    "win_speed_test_done": "OpenSSL benchmark finished",
    "win_conn_popup_summary": "Show a brief pop-up near the taskbar clock when VPN connects or disconnects",
    "win_chips_scroll_left": "Scroll groups left",
    "win_chips_scroll_right": "Scroll groups right",
    "win_drop_global_title": "Drop .ovpn / .zip files to stage import",
    "win_drop_global_sub": "Opens Bulk Import so you can pick a group or enter credentials first",
}

WIN_EXTRA_FA = {
    "win_admin_banner": "برای ساخت آداپتور Wintun و اتصال VPN دسترسی Administrator لازم است — کلیک کنید.",
    "win_relaunch_admin": "اجرا با دسترسی مدیر",
    "win_route_bypass_title": "دور زدن روت‌ها (Split Tunneling)",
    "win_route_bypass_summary": "مستثنی کردن شبکه داخلی یا آی‌پی‌های خاص از تونل VPN",
    "win_route_bypass_hint": "هر آی‌پی یا ساب‌نت (CIDR) را در یک خط بنویسید:",
    "win_start_with_windows": "اجرای خودکار با ویندوز",
    "win_start_with_windows_summary": "اجرای خودکار میناب هنگام ورود به ویندوز",
    "win_minimize_to_tray": "کوچک‌شدن در نوار ساعت (System Tray)",
    "win_minimize_to_tray_summary": "نگه‌داشتن برنامه و اتصال در گوشه نوار وظیفه هنگام بستن پنجره",
    "win_floating_widget": "ویجت شناور دسکتاپ",
    "win_floating_widget_summary": "نمایش کارت کوچک گوی اتصال و سرعت لحظه‌ای روی صفحه",
    "win_create_shortcut": "ساخت میانبر روی دسکتاپ",
    "win_create_shortcut_summary": "ساخت آیکون Minab OpenVPN روی دسکتاپ ویندوز",
    "win_shortcut_created": "میانبر دسکتاپ ساخته شد.",
    "win_openvpn_path_title": "مسیر موتور OpenVPN",
    "win_openvpn_path_bundled": "موتور داخلی OpenVPN 2.6.23 + Wintun",
    "win_open_data_folder": "باز کردن پوشه داده‌ها",
    "win_open_data_folder_summary": "باز کردن پوشه ذخیره پروفایل‌ها و لاگ‌ها",
    "win_drop_hint": "فایل‌های .ovpn یا .zip را اینجا بکشید و رها کنید یا برای انتخاب کلیک کنید",
    "win_drop_admin_hint": "در حالت اجرا با دسترسی مدیر، کشیدن فایل از ویندوز محدود می‌شود — اینجا کلیک کنید یا از دکمه‌ها استفاده نمایید.",
    "win_raw_ovpn": "متن خام / تولیدشده .ovpn",
    "win_rename_config": "تغییر نام کانفیگ",
    "win_edit_ovpn": "ویرایش کانفیگ",
    "win_export_ovpn": "اشتراک / خروجی .ovpn",
    "win_connect_log": "گزارش لحظه‌ای اتصال OpenVPN",
    "win_speed_test_done": "بنچمارک سرعت OpenSSL انجام شد",
    "win_conn_popup_summary": "نمایش اعلان کوتاه بالای ساعت نوار وظیفه هنگام وصل یا قطع شدن وی‌پی‌ان",
    "win_chips_scroll_left": "اسکرول گروه‌ها به چپ",
    "win_chips_scroll_right": "اسکرول گروه‌ها به راست",
    "win_drop_global_title": "فایل‌های .ovpn یا .zip را برای افزودن رها کنید",
    "win_drop_global_sub": "صفحه افزودن باز می‌شود تا ابتدا گروه یا نام کاربری و رمز را مشخص کنید",
}


def parse_strings_xml(xml_path: Path) -> dict[str, str]:
    out: dict[str, str] = {}
    if not xml_path.exists():
        return out
    tree = ET.parse(xml_path)
    root = tree.getroot()
    for elem in root:
        if elem.tag != "string":
            continue
        name = elem.attrib.get("name", "")
        if not (name.startswith("minab_") or name in CORE_KEYS):
            continue
        txt = clean_android_string(inner_xml_text(elem))
        if txt:
            out[name] = txt
    return out


def sync_locales() -> dict[str, int]:
    out_dir = ASSETS_OUT / "i18n"
    out_dir.mkdir(parents=True, exist_ok=True)
    locale_dirs = {
        "en": "values",
        "fa": "values-fa",
        "ar": "values-ar",
        "tr": "values-tr",
        "ru": "values-ru",
        "de": "values-de",
        "fr": "values-fr",
        "zh": "values-zh-rCN",
    }
    base_en = parse_strings_xml(MAIN_RES / "values" / "strings.xml")
    base_en.update(WIN_EXTRA_EN)
    counts: dict[str, int] = {}

    for lang, folder in locale_dirs.items():
        merged = dict(base_en)
        if lang != "en":
            merged.update(parse_strings_xml(MAIN_RES / folder / "strings.xml"))
            if lang == "fa":
                merged.update(WIN_EXTRA_FA)
        # Normalise Windows wording cleanly in About/FAQ without mutating Android source files
        (out_dir / f"{lang}.json").write_text(
            json.dumps(merged, ensure_ascii=False, separators=(",", ":")),
            encoding="utf-8",
        )
        counts[lang] = len(merged)
    return counts


def main() -> None:
    codes = sync_flags()
    sync_fonts()
    sync_logo_and_icon()
    counts = sync_locales()
    print(f"Synced {len(codes)} country SVG flags (+ globe.svg)")
    print(f"Synced Vazirmatn fonts + logo.png + minab.ico")
    print(f"Synced locales: {counts}")


if __name__ == "__main__":
    main()
