"""Fits how the game turns an effect's colours into what is on the screen, for the preview (GameLook.cs reads the result).

    python -I fit.py night.csv day.csv …      (needs numpy and scipy)

Each csv is one kind of light: file r,g,b (colour x brightness), game r,g,b (0-255), measured on a white texture with draw
mode Blend. It needs greys from dark to white, single colours, and a few mixed colours brighter than 1. The result goes to
src/VfxEditor/Files/game-look/<name>.json; a light shows up in the preview as soon as its file is there.
"""
import json, os, sys
import numpy as np
from scipy.interpolate import PchipInterpolator
from scipy.optimize import least_squares

OUT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '../../src/VfxEditor/Files/game-look'))
TITLES = {'night': '夜晚¦Night', 'day': '白天¦Day', 'indoor': '室内¦Indoors'}
STEPS = 60
NAMES = ['knee', 'squeeze', 'leak', 'power', 'growth', 'blue']


def curve_of(X, Y):
    """What greys turn into: even steps from 0 to the grey that is already white."""
    grey = [i for i, x in enumerate(X) if x[0] == x[1] == x[2]]
    at = sorted((X[i][0], Y[i].mean() / 255) for i in grey)
    white = next((x for x, y in at if y >= 0.995), None)
    if white is None: raise SystemExit('the greys never reach white: measure brighter ones')
    at = [(0, 0)] + [p for p in at if 0 < p[0] <= white]
    steps = np.linspace(0, white, STEPS + 1)
    return white, np.round(PchipInterpolator(*zip(*at))(steps), 4)


def shown(p, X, white, curve):
    """The same arithmetic as ToGame in GameLook.cs."""
    knee, squeeze, leak, power, growth, blue = p
    level = (X * [1, 1, blue]).max(1, keepdims=True)
    over = np.where(level > knee, knee / np.maximum(level, 1e-9), 1)
    z = np.maximum(np.interp(X * over ** squeeze, np.linspace(0, white, STEPS + 1), curve), 1e-6) ** power
    k = leak + growth * (1 - over)
    return 255 * np.clip(np.maximum(z * (1 - 3 * k) + z.sum(1, keepdims=True) * k, 0) ** (1 / power), 0, 1)


def fit(X, Y, white, curve):
    best = None
    low, high = [0.2, 0, 0, 0.8, 0, 0.2], [2, 0.9, 0.3, 2.5, 0.3, 1.5]
    for knee in (0.4, 0.5, 0.7):
        for blue in (0.4, 0.7):
            start = np.array([knee, 0.25, 0.08, 1.2, 0.03, blue])
            error = lambda p: (shown(p, X, white, curve) - Y).ravel()
            r = least_squares(lambda p: np.append(error(p), 0.01 * (p - start)), start, bounds=(low, high))
            r = least_squares(lambda p: np.append((error(p) / 6) ** 3, 0.01 * (p - start)), r.x, bounds=(low, high)) # the largest error counts most
            if best is None or r.cost < best.cost: best = r
    return best.x


def main(path):
    name = os.path.splitext(os.path.basename(path))[0]
    rows = np.loadtxt(path, delimiter=',', comments='#')
    X, Y = rows[:, :3], rows[:, 3:]
    white, curve = curve_of(X, Y)
    p = np.round(fit(X, Y, white, curve), 4)
    worst = np.abs(shown(p, X, white, curve) - Y).max()
    # How it does on colours it has not seen: each colour left out in turn
    unseen = []
    for i in range(len(X)):
        if X[i][0] == X[i][1] == X[i][2]: continue
        rest = np.arange(len(X)) != i
        unseen.append(np.abs(shown(fit(X[rest], Y[rest], white, curve), X[i:i + 1], white, curve) - Y[i:i + 1]).max())
    print(f'{name}: {len(X)} colours, worst channel off by {worst:.1f}; left out in turn, by {np.mean(unseen):.1f} on average and {max(unseen):.1f} at worst')
    os.makedirs(OUT, exist_ok=True)
    with open(os.path.join(OUT, name + '.json'), 'w', encoding='utf-8', newline='\n') as f:
        samples = ',\n'.join('  ' + json.dumps([[float(v) for v in x], [int(v) for v in y]]) for x, y in zip(X, Y))
        f.write('{\n "title": ' + json.dumps(TITLES.get(name, name), ensure_ascii=False) + ',\n')
        for key, value in zip(NAMES, p): f.write(f' "{key}": {value:g},\n')
        f.write(f' "white": {white:g},\n "curve": {json.dumps([float(v) for v in curve])},\n "samples": [\n{samples}\n ]\n}}\n')


for path in sys.argv[1:]: main(path)
