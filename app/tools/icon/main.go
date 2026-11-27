// Draws the Zapret KVN app icon (gradient rounded tile with a power ring) at several sizes and writes a PNG-compressed .ico.
package main

import (
	"bytes"
	"path/filepath"
	"encoding/binary"
	"image"
	"image/color"
	"image/png"
	"math"
	"os"
)

func smooth(e0, e1, x float64) float64 { t := math.Max(0, math.Min(1, (x-e0)/(e1-e0))); return t * t * (3 - 2*t) }
func lerp(a, b, t float64) float64      { return a + (b-a)*t }

// signed distance to a rounded square of half-size h centred at 0, corner radius r
func sdRound(x, y, h, r float64) float64 {
	qx, qy := math.Abs(x)-(h-r), math.Abs(y)-(h-r)
	return math.Hypot(math.Max(qx, 0), math.Max(qy, 0)) + math.Min(math.Max(qx, qy), 0) - r
}

// distance from p to segment a-b
func sdSeg(px, py, ax, ay, bx, by float64) float64 {
	dx, dy := bx-ax, by-ay
	t := math.Max(0, math.Min(1, ((px-ax)*dx+(py-ay)*dy)/(dx*dx+dy*dy)))
	return math.Hypot(px-(ax+t*dx), py-(ay+t*dy))
}

// distance to a circular arc of radius R from angle a0..a1 (radians, screen coords, clockwise)
func sdArc(px, py, R, a0, a1 float64) float64 {
	ang := math.Atan2(py, px)
	for ang < a0 {
		ang += 2 * math.Pi
	}
	if ang <= a1 {
		return math.Abs(math.Hypot(px, py) - R)
	}
	d0 := math.Hypot(px-R*math.Cos(a0), py-R*math.Sin(a0))
	d1 := math.Hypot(px-R*math.Cos(a1), py-R*math.Sin(a1))
	return math.Min(d0, d1)
}

func render(n int) *image.RGBA {
	img := image.NewRGBA(image.Rect(0, 0, n, n))
	s := float64(n)
	half := s/2 - 0.5
	stroke := math.Max(0.085*s, 1.7) / 2 // half thickness of the glyph
	R := 0.27 * s
	gap := 32 * math.Pi / 180
	a0, a1 := -math.Pi/2+gap, -math.Pi/2-gap+2*math.Pi // gap at the top
	for py := 0; py < n; py++ {
		for px := 0; px < n; px++ {
			x, y := float64(px)-half, float64(py)-half
			d := sdRound(x, y, s/2-0.5, 0.225*s)
			cover := 1 - smooth(-0.6, 0.6, d)
			if cover <= 0 {
				continue
			}
			t := ((x+half)/s + (y+half)/s) / 2
			r := lerp(76, 124, t)
			g := lerp(160, 92, t)
			b := lerp(255, 255, t)
			// soft top highlight
			hl := 0.20 * (1 - smooth(0, 0.62, (y+half)/s))
			r, g, b = lerp(r, 255, hl), lerp(g, 255, hl), lerp(b, 255, hl)
			// glyph: power ring + bar, white
			gd := math.Min(sdArc(x, y, R, a0, a1), sdSeg(x, y, 0, -0.30*s, 0, -0.03*s)) - stroke
			gc := 1 - smooth(-0.6, 0.6, gd)
			r, g, b = lerp(r, 255, gc), lerp(g, 255, gc), lerp(b, 255, gc)
			img.SetRGBA(px, py, color.RGBA{uint8(r*cover + 0.5), uint8(g*cover + 0.5), uint8(b*cover + 0.5), uint8(255*cover + 0.5)})
		}
	}
	return img
}

func main() {
	dir := "."
	if len(os.Args) > 1 {
		dir = os.Args[1]
	}
	os.MkdirAll(dir, 0o755)
	sizes := []int{16, 20, 24, 32, 40, 48, 64, 128, 256}
	var pngs [][]byte
	for _, n := range sizes {
		var buf bytes.Buffer
		if err := png.Encode(&buf, render(n)); err != nil {
			panic(err)
		}
		pngs = append(pngs, buf.Bytes())
		if n == 256 || n == 64 {
			os.WriteFile(filepath.Join(dir, "icon-"+itoa(n)+".png"), buf.Bytes(), 0o644)
		}
	}
	var out bytes.Buffer
	binary.Write(&out, binary.LittleEndian, [3]uint16{0, 1, uint16(len(sizes))})
	off := 6 + 16*len(sizes)
	for i, n := range sizes {
		w := byte(n)
		if n >= 256 {
			w = 0
		}
		out.Write([]byte{w, w, 0, 0})
		binary.Write(&out, binary.LittleEndian, [2]uint16{1, 32})
		binary.Write(&out, binary.LittleEndian, [2]uint32{uint32(len(pngs[i])), uint32(off)})
		off += len(pngs[i])
	}
	for _, p := range pngs {
		out.Write(p)
	}
	if err := os.WriteFile(filepath.Join(dir, "ZapretKVN.ico"), out.Bytes(), 0o644); err != nil {
		panic(err)
	}
}

func itoa(n int) string {
	if n == 0 {
		return "0"
	}
	s := ""
	for n > 0 {
		s = string(rune('0'+n%10)) + s
		n /= 10
	}
	return s
}
