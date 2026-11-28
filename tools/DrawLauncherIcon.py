"""Draw the launcher icon at the desktop and taskbar sizes Windows uses."""

from pathlib import Path

from PIL import Image, ImageDraw


icon = Image.new("RGBA", (512, 512))
draw = ImageDraw.Draw(icon)
draw.rounded_rectangle((24, 24, 488, 488), radius=106, fill="#0b131f", outline="#304356", width=9)
draw.ellipse((113, 103, 400, 390), fill="#162c41", outline="#3e6581", width=10)
draw.arc((112, 103, 401, 390), 199, 342, fill="#9bdcf2", width=25)

orbit = Image.new("RGBA", icon.size)
draw_orbit = ImageDraw.Draw(orbit)
draw_orbit.arc((62, 190, 450, 310), 6, 178, fill="#8bd5ed", width=20)
orbit = orbit.rotate(27, resample=Image.Resampling.BICUBIC)
icon.alpha_composite(orbit)
draw.ellipse((367, 129, 408, 170), fill="#e6f8ff")

path = Path(__file__).resolve().parents[1] / "assets" / "Launcher.ico"
frames = [icon.resize((size, size), Image.Resampling.LANCZOS) for size in (16, 20, 24, 32, 40, 48, 64, 128, 256)]
frames[-1].save(path, append_images=frames[:-1], sizes=[frame.size for frame in frames])
