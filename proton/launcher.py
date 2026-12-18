"""Graphical Exo One VR setup and launcher for Steam on Linux."""

import json
from pathlib import Path
from queue import Empty, Queue
import shutil
import subprocess
from threading import Thread
import webbrowser

import install
import steam_launch


try:
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk
except ImportError:
    message = "Install Tk support for Python 3 from your software manager, then reopen Exo One VR."
    if shutil.which("zenity"):
        subprocess.run(["zenity", "--error", "--text", message], check=False)
    elif shutil.which("kdialog"):
        subprocess.run(["kdialog", "--error", message], check=False)
    elif shutil.which("notify-send"):
        subprocess.run(["notify-send", "Exo One VR", message], check=False)
    raise SystemExit(message)


class Launcher:
    def __init__(self, root, metadata, game=None, archives=None):
        self.root = root
        self.metadata = metadata
        self.archives = archives
        self.game = game
        self.queue = Queue()
        self.running = False
        self.status = tk.StringVar()
        self.folder = tk.StringVar()
        root.title("Exo One VR Launcher")
        root.geometry("850x478")
        root.resizable(False, False)
        root.configure(bg="#0b111a")

        canvas = tk.Canvas(root, width=850, height=478, highlightthickness=0, bg="#0b111a")
        canvas.pack(fill="both", expand=True)
        try:
            self.backdrop = tk.PhotoImage(file=install.PACKAGE / "IntroBackdrop.png").subsample(3, 3)
            canvas.create_image(850, 478, image=self.backdrop, anchor="se")
        except tk.TclError:
            pass
        canvas.create_rectangle(0, 0, 474, 478, fill="#0b111a", outline="")
        canvas.create_text(33, 38, text="STROMFOX PRESENTS", anchor="w",
                           fill="#9edff0", font=("TkDefaultFont", 10, "bold"))
        canvas.create_text(31, 81, text="Exo One VR", anchor="w",
                           fill="#f5f8fc", font=("TkDefaultFont", 30, "bold"))
        canvas.create_text(34, 127, text=f"STEAM PROTON   /   {metadata['Version']}", anchor="w",
                           fill="#a9b9cb", font=("TkDefaultFont", 9))
        canvas.create_text(34, 176, text="Steam game folder", anchor="w",
                           fill="#9edff0", font=("TkDefaultFont", 10, "bold"))
        folder = tk.Label(canvas, textvariable=self.folder, bg="#0b111a", fg="#e0e9f2",
                          justify="left", wraplength=400, anchor="nw", font=("TkDefaultFont", 10))
        canvas.create_window(32, 188, window=folder, anchor="nw", width=407)
        status = tk.Label(canvas, textvariable=self.status, bg="#0b111a", fg="#c4d4e4",
                          justify="left", wraplength=407, anchor="nw", font=("TkDefaultFont", 11))
        canvas.create_window(32, 259, window=status, anchor="nw", width=414)
        self.progress = ttk.Progressbar(canvas, mode="indeterminate", length=410)
        self.progress_item = canvas.create_window(34, 340, window=self.progress, anchor="w", state="hidden")
        self.canvas = canvas
        self.primary = self.button("Install VR", self.primary_action, "#a0e2f2", "#08131c")
        self.secondary = self.button("Browse", self.browse)
        self.remove = self.button("Uninstall", self.ask_remove)
        self.guide = self.button("Setup guide", self.open_guide, "#0b111a", "#9edff0")
        canvas.create_window(34, 382, window=self.primary, width=135, height=39, anchor="w")
        canvas.create_window(181, 382, window=self.secondary, width=110, height=39, anchor="w")
        canvas.create_window(303, 382, window=self.remove, width=107, height=39, anchor="w")
        canvas.create_window(34, 434, window=self.guide, width=102, height=28, anchor="w")
        root.protocol("WM_DELETE_WINDOW", self.close)
        root.after(100, self.update_status)
        self.refresh()

    def button(self, text, command, background="#203447", foreground="#f2f6fb"):
        return tk.Button(self.canvas, text=text, command=command, bg=background, fg=foreground,
                         activebackground="#d0eff6", activeforeground="#08131c",
                         disabledforeground="#688094", relief="flat", borderwidth=0,
                         font=("TkDefaultFont", 10, "bold"), cursor="hand2")

    def refresh(self):
        self.folder.set(str(self.game) if self.game else "Choose the folder for your Steam copy of Exo One.")
        self.installed = self.game is not None and (self.game / install.STATE).is_file()
        self.current = False
        problem = None
        if self.installed:
            try:
                shared = install.normalize(self.metadata["SharedFiles"])
                state = install.read_state(self.game, shared)
                self.current = (state.get(install.PLUGIN) == [self.metadata["PluginHash"].lower()]
                                and install.PRELOADER in state
                                and all(install.game_path(self.game, name).is_file() for name in {*shared, *state}))
            except (OSError, ValueError) as error:
                problem = str(error)
        self.primary.configure(text="Launch VR" if self.current else "Install VR",
                               state="normal" if self.game else "disabled")
        self.remove.configure(state="normal" if self.installed else "disabled")
        self.secondary.configure(state="normal")
        self.status.set(problem or ("Start SteamVR, then select Launch VR." if self.current else
                                    "A legitimate Steam copy of Exo One is required."))

    def browse(self):
        folder = filedialog.askdirectory(parent=self.root, title="Select Exo One's Steam game folder",
                                         initialdir=self.game or Path.home(), mustexist=True)
        if folder:
            self.game = Path(folder).resolve()
            self.refresh()

    def primary_action(self):
        if self.current:
            self.start(lambda: steam_launch.launch(self.game, self.metadata), repair_on_error=True)
        else:
            self.start(self.install_game)

    def install_game(self):
        install.install(self.game, self.metadata, self.archives, lambda text: self.queue.put(("status", text)))
        return "VR files are installed. Start SteamVR, then select Launch VR."

    def ask_remove(self):
        if messagebox.askyesno("Uninstall Exo One VR", "Remove the installed VR files?", parent=self.root):
            self.start(self.remove_game)

    def remove_game(self):
        install.uninstall(self.game, self.metadata,
                          lambda: steam_launch.remove_override(self.game, self.metadata["AppId"]))
        return "VR files were removed. Your VR settings and logs are in the game folder."

    def start(self, work, repair_on_error=False):
        if self.running:
            return
        self.running = True
        self.status.set("Working...")
        for button in (self.primary, self.secondary, self.remove):
            button.configure(state="disabled")
        self.canvas.itemconfigure(self.progress_item, state="normal")
        self.progress.start(16)

        def run():
            try:
                self.queue.put(("done", work()))
            except install.INSTALL_ERRORS as error:
                message = str(error)
                if repair_on_error and message.startswith("The installed VR file needs repair"):
                    self.queue.put(("repair", message))
                else:
                    self.queue.put(("error", message))

        Thread(target=run, daemon=True).start()

    def update_status(self):
        try:
            while True:
                kind, message = self.queue.get_nowait()
                if kind != "status":
                    self.running = False
                    self.progress.stop()
                    self.canvas.itemconfigure(self.progress_item, state="hidden")
                    self.refresh()
                    if kind == "repair":
                        self.current = False
                        self.primary.configure(text="Repair VR")
                self.status.set(message)
        except Empty:
            pass
        self.root.after(100, self.update_status)

    def open_guide(self):
        webbrowser.open("https://github.com/StromFox/ExoOneVR#install-and-play-on-linux")

    def close(self):
        if not self.running:
            self.root.destroy()


def main():
    metadata = json.loads((install.PACKAGE / "payload.json").read_text(encoding="utf-8-sig"))
    root = tk.Tk()
    try:
        game = next((game for game, _ in steam_launch.installed_games(metadata["AppId"])), None)
    except OSError:
        game = None
    Launcher(root, metadata, game)
    root.mainloop()


if __name__ == "__main__":
    main()
