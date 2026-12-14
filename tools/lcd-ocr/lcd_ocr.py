"""Robot LCD metraj okuma prototipi (Faz 3 – LCD OCR).

Kullanım:
    python lcd_ocr.py <lens10.insv> <labels.json> <out.json> [--master master-360.mp4]

Nasıl çalışır:
  1. LCD, robota sabit olan arka lensin (VID_..._10_...insv) görüntüsünde hep aynı yerde
     ve 180° dönük durur. Dikişli 360 videoda ise Studio ufku sabitlediği için yer değiştirir,
     bu yüzden okuma ham lens dosyasından yapılır.
  2. Sadece anahtar kareler çözülür (~2 kare/sn), LCD bölgesi kesilip 180° çevrilir.
  3. Kesit, referans kareye faz korelasyonuyla hizalanır (titreşim, montaj kayması).
  4. "+DD.DD m" alanındaki 4 basamak yuvası, etiketli karelerden çıkarılan şablonlarla
     normalize çapraz korelasyonla sınıflandırılır (b = boş onlar basamağı).
  5. Güveni düşük ve komşularıyla hız sınırına (0.6 m/s) uymayan okumalar atılır.
  6. --master verilirse ses zarfı çapraz korelasyonuyla master zaman kayması bulunur.

labels.json: {"120": "+30.96", "50": "+4.03", ...}  (lens zamanı, saniye -> ekrandaki değer)
"""
import argparse, glob, json, os, subprocess, tempfile

import cv2
import numpy as np

CROP = "crop=440:260:1140:690,rotate=PI"       # lens 10, 2944x2880, ONE RS 1-Inch montajı
SLOTS = {"t": 124, "u": 154, "d1": 207, "d2": 237}  # referans kesitte basamak x'leri
Y0, H, W = 92, 30, 30
FPS = 30000 / 1001


def extract_keyframes(video, outdir):
    subprocess.run(["ffmpeg", "-v", "error", "-skip_frame", "nokey", "-i", video, "-vsync", "0",
                    "-frame_pts", "1", "-vf", CROP, "-f", "image2", os.path.join(outdir, "k_%06d.png")],
                   check=True)
    files = sorted(glob.glob(os.path.join(outdir, "k_*.png")))
    return [(int(os.path.basename(f)[2:8]) / FPS, f) for f in files]


class Reader:
    def __init__(self, ref_gray):
        self.ref = ref_gray.astype(np.float32)
        self.win = cv2.createHanningWindow(self.ref.shape[::-1], cv2.CV_32F)
        self.templates = {}

    def register(self, im):
        (dx, dy), _ = cv2.phaseCorrelate(self.ref, im.astype(np.float32), self.win)
        return dx, dy

    def cells(self, im, dx, dy, margin=4):
        return {k: cv2.getRectSubPix(im, (W + 2 * margin, H + 2 * margin), (x + dx + W / 2, Y0 + dy + H / 2))
                for k, x in SLOTS.items()}

    def learn(self, im, text):
        dx, dy = self.register(im)
        digits = text.lstrip("+").replace(".", "").rjust(4, " ")
        for (k, cell), ch in zip(self.cells(im, dx, dy).items(), digits):
            self.templates.setdefault("b" if ch == " " else ch, []).append(cell[4:4 + H, 4:4 + W])

    def read(self, im):
        if im.mean() < 20:
            return None, 0.0
        dx, dy = self.register(im)
        if abs(dx) > 25 or abs(dy) > 25:
            return None, 0.0
        text, conf = "", 1.0
        for k, cell in self.cells(im, dx, dy).items():
            scores = sorted(((max(cv2.matchTemplate(cell.astype(np.float32), t.astype(np.float32),
                                                    cv2.TM_CCOEFF_NORMED).max() for t in ts), ch)
                             for ch, ts in self.templates.items()), reverse=True)
            sc, ch = scores[0]
            text += "" if ch == "b" else ch
            if k == "u":
                text += "."
            conf = min(conf, float(sc))
        try:
            return float(text), conf
        except ValueError:
            return None, 0.0


def consistent(readings, min_conf=0.85, max_speed=0.6, window=4.0, min_support=2):
    r = [(t, v, c) for t, v, c in readings if v is not None and c >= min_conf]
    keep = []
    for t, v, c in r:
        support = sum(1 for t2, v2, _ in r
                      if t2 != t and abs(t2 - t) <= window and abs(v2 - v) <= max_speed * abs(t2 - t) + 0.3)
        if support >= min_support:
            keep.append({"t": round(t, 3), "m": v, "conf": round(c, 3)})
    return keep


def audio_offset(master, lens, seconds=120):
    def env(path, dur):
        raw = subprocess.run(["ffmpeg", "-v", "error", "-i", path, "-vn", "-ac", "1", "-ar", "4000",
                              "-t", str(dur), "-f", "s16le", "-"], capture_output=True, check=True).stdout
        x = np.abs(np.frombuffer(raw, np.int16).astype(np.float32))
        x = x[: len(x) // 40 * 40].reshape(-1, 40).mean(1)   # 100 Hz zarf
        return x - x.mean()
    m, l = env(master, seconds), env(lens, seconds + 60)
    c = np.correlate(l, m[: 60 * 100], "valid")
    return float(c.argmax()) / 100.0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("lens10"); ap.add_argument("labels"); ap.add_argument("out")
    ap.add_argument("--master")
    ap.add_argument("--ref", type=float, default=120.0,
                    help="SLOTS koordinatlarının ölçüldüğü referans kare (lens zamanı, sn)")
    a = ap.parse_args()
    labels = {float(k): v for k, v in json.load(open(a.labels)).items()}
    with tempfile.TemporaryDirectory() as tmp:
        frames = extract_keyframes(a.lens10, tmp)
        near = lambda t: min(frames, key=lambda f: abs(f[0] - t))[1]
        reader = Reader(cv2.imread(near(a.ref), 0))
        for t, text in labels.items():
            reader.learn(cv2.imread(near(t), 0), text)
        readings = [(t, *reader.read(cv2.imread(f, 0))) for t, f in frames]
    result = {"samples": consistent(readings), "frames": len(readings)}
    if a.master:
        result["master_offset_s"] = audio_offset(a.master, a.lens10)
    json.dump(result, open(a.out, "w"), indent=1)
    print(f"{len(result['samples'])}/{len(readings)} kare kabul edildi", result.get("master_offset_s", ""))


if __name__ == "__main__":
    main()
