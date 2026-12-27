#!/usr/bin/env swift
// Aegis Energy Shields — Hybrid Art Pipeline & Sprite Sheet Packer (macOS CoreGraphics + ImageIO)
// Usage: swift scripts/sprite_packer.swift [project_root]
// Automatically ingests any raw PNGs in art_raw/<name>.png (with border flood-fill chroma cutout + despill)
// and falls back to multi-layered NASA-punk procedural hardware rendering for any missing raw sprite.

import Foundation
import CoreGraphics
import ImageIO

// MARK: - RGBA Image Buffer (Top-Left Origin, Straight Alpha)

struct RGBAImage {
    let width: Int
    let height: Int
    var data: [UInt8] // width * height * 4 (R, G, B, A) straight alpha

    init(width: Int, height: Int) {
        self.width = width
        self.height = height
        self.data = [UInt8](repeating: 0, count: width * height * 4)
    }

    @inline(__always)
    func idx(_ x: Int, _ y: Int) -> Int { (y * width + x) * 4 }

    func toCGImage() -> CGImage? {
        // Convert straight alpha -> premultiplied RGBA for CGImage
        var premul = [UInt8](repeating: 0, count: data.count)
        for i in stride(from: 0, to: data.count, by: 4) {
            let a = Int(data[i + 3])
            premul[i + 3] = UInt8(a)
            if a == 255 {
                premul[i] = data[i]
                premul[i + 1] = data[i + 1]
                premul[i + 2] = data[i + 2]
            } else if a > 0 {
                premul[i]     = UInt8((Int(data[i])     * a + 127) / 255)
                premul[i + 1] = UInt8((Int(data[i + 1]) * a + 127) / 255)
                premul[i + 2] = UInt8((Int(data[i + 2]) * a + 127) / 255)
            }
        }
        let cs = CGColorSpaceCreateDeviceRGB()
        let bitmapInfo = CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue
        guard let provider = CGDataProvider(data: Data(premul) as CFData) else { return nil }
        return CGImage(
            width: width,
            height: height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: width * 4,
            space: cs,
            bitmapInfo: CGBitmapInfo(rawValue: bitmapInfo),
            provider: provider,
            decode: nil,
            shouldInterpolate: true,
            intent: .defaultIntent
        )
    }

    static func fromCGImage(_ cg: CGImage) -> RGBAImage {
        let w = cg.width
        let h = cg.height
        var premul = [UInt8](repeating: 0, count: w * h * 4)
        let cs = CGColorSpaceCreateDeviceRGB()
        let bitmapInfo = CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue
        if let ctx = CGContext(
            data: &premul,
            width: w,
            height: h,
            bitsPerComponent: 8,
            bytesPerRow: w * 4,
            space: cs,
            bitmapInfo: bitmapInfo
        ) {
            ctx.draw(cg, in: CGRect(x: 0, y: 0, width: w, height: h))
        }
        var out = RGBAImage(width: w, height: h)
        for i in stride(from: 0, to: premul.count, by: 4) {
            let a = Int(premul[i + 3])
            out.data[i + 3] = UInt8(a)
            if a == 255 {
                out.data[i] = premul[i]
                out.data[i + 1] = premul[i + 1]
                out.data[i + 2] = premul[i + 2]
            } else if a > 0 {
                out.data[i]     = UInt8(min(255, (Int(premul[i])     * 255 + a / 2) / a))
                out.data[i + 1] = UInt8(min(255, (Int(premul[i + 1]) * 255 + a / 2) / a))
                out.data[i + 2] = UInt8(min(255, (Int(premul[i + 2]) * 255 + a / 2) / a))
            }
        }
        return out
    }

    static func load(path: String) -> RGBAImage? {
        let url = URL(fileURLWithPath: path)
        guard let src = CGImageSourceCreateWithURL(url as CFURL, nil),
              let cg = CGImageSourceCreateImageAtIndex(src, 0, nil) else { return nil }
        return RGBAImage.fromCGImage(cg)
    }

    func savePNG(to path: String) -> Bool {
        // Save as standard 8-bit RGBA PNG (color_type=6) via ImageIO
        guard let cg = toCGImage() else { return false }
        let url = URL(fileURLWithPath: path)
        guard let dest = CGImageDestinationCreateWithURL(url as CFURL, "public.png" as CFString, 1, nil) else {
            return false
        }
        CGImageDestinationAddImage(dest, cg, nil)
        return CGImageDestinationFinalize(dest)
    }

    func savePNGOrExit(to path: String) {
        if !savePNG(to: path) {
            fputs("ERROR: Failed to write PNG atlas: \(path)\n", stderr)
            exit(1)
        }
    }
}

// MARK: - CoreGraphics Drawing Helper (Top-Left Coordinate System)

func renderTopLeft(width: Int, height: Int, _ draw: (CGContext) -> Void) -> RGBAImage {
    var premul = [UInt8](repeating: 0, count: width * height * 4)
    let cs = CGColorSpaceCreateDeviceRGB()
    let bitmapInfo = CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue
    guard let ctx = CGContext(
        data: &premul,
        width: width,
        height: height,
        bitsPerComponent: 8,
        bytesPerRow: width * 4,
        space: cs,
        bitmapInfo: bitmapInfo
    ) else { return RGBAImage(width: width, height: height) }
    ctx.setAllowsAntialiasing(true)
    ctx.setShouldAntialias(true)
    ctx.interpolationQuality = .high
    // Flip to top-left origin
    ctx.translateBy(x: 0, y: CGFloat(height))
    ctx.scaleBy(x: 1, y: -1)
    draw(ctx)
    guard let cg = ctx.makeImage() else { return RGBAImage(width: width, height: height) }
    return RGBAImage.fromCGImage(cg)
}

func cgColor(_ r: CGFloat, _ g: CGFloat, _ b: CGFloat, _ a: CGFloat = 1.0) -> CGColor {
    CGColor(colorSpace: CGColorSpaceCreateDeviceRGB(), components: [r, g, b, a])!
}

func hexColor(_ hex: UInt32, _ a: CGFloat = 1.0) -> CGColor {
    let r = CGFloat((hex >> 16) & 0xFF) / 255.0
    let g = CGFloat((hex >> 8) & 0xFF) / 255.0
    let b = CGFloat(hex & 0xFF) / 255.0
    return cgColor(r, g, b, a)
}

// MARK: - Palette Constants (Home & Harbor Descendant NASA-Punk)

struct Palette {
    static let ceramicWhite:    UInt32 = 0xA4ACB4
    static let titanium:        UInt32 = 0x7A848E
    static let slate:           UInt32 = 0x3A4654
    static let darkSteel:       UInt32 = 0x26303B
    static let deepRecess:      UInt32 = 0x161C24
    static let outline:         UInt32 = 0x10141A
    static let brass:           UInt32 = 0xA87242
    static let cyan:            UInt32 = 0x64C6D4
    static let cyanCore:        UInt32 = 0xD2F4F8
    static let cyanDeep:        UInt32 = 0x2A7E96
    static let emerald:         UInt32 = 0x52BA9A
    static let emeraldDeep:     UInt32 = 0x24785E
    static let violet:          UInt32 = 0xB87CC8
    static let violetDeep:      UInt32 = 0x7A4888
    static let catalogPlum:     UInt32 = 0x8A5490
    static let blueprintIndigo: UInt32 = 0x1A3452
    static let amber:           UInt32 = 0xD88A38
    static let recipeGold:      UInt32 = 0xC8943A
    static let crimson:         UInt32 = 0xD64652
}

// MARK: - Chroma Key Cutout, Despill, Trim, Bicubic Fit

enum ChromaHint {
    case auto
    case magenta
    case green
}

func removeChromaBackground(_ src: RGBAImage, hint: ChromaHint = .auto) -> RGBAImage {
    let w = src.width
    let h = src.height
    var out = src

    // Sample 4 corners (6x6 each) to check existing transparency & background color
    var sampleR: [Int] = []
    var sampleG: [Int] = []
    var sampleB: [Int] = []
    var sampleA: [Int] = []
    let patch = min(6, min(w, h) / 4)
    let corners = [(0, 0), (max(0, w - patch), 0), (0, max(0, h - patch)), (max(0, w - patch), max(0, h - patch))]
    for (cx, cy) in corners {
        for dy in 0..<max(1, patch) {
            for dx in 0..<max(1, patch) {
                let i = src.idx(min(w - 1, cx + dx), min(h - 1, cy + dy))
                sampleR.append(Int(src.data[i]))
                sampleG.append(Int(src.data[i + 1]))
                sampleB.append(Int(src.data[i + 2]))
                sampleA.append(Int(src.data[i + 3]))
            }
        }
    }
    sampleR.sort(); sampleG.sort(); sampleB.sort(); sampleA.sort()
    let mid = sampleR.count / 2
    let bgR = Double(sampleR[mid])
    let bgG = Double(sampleG[mid])
    let bgB = Double(sampleB[mid])
    let bgA = sampleA[mid]

    // Already transparent PNG
    if bgA < 25 {
        return out
    }

    // Classify background chroma mode
    let isMagentaBG: Bool
    let isGreenBG: Bool
    switch hint {
    case .magenta:
        isMagentaBG = (bgR > 140 && bgB > 140 && bgG < min(bgR, bgB) - 40)
        isGreenBG = false
    case .green:
        isGreenBG = (bgG > 140 && bgR < bgG - 40 && bgB < bgG - 40)
        isMagentaBG = false
    case .auto:
        isMagentaBG = (bgR > 140 && bgB > 140 && bgG < min(bgR, bgB) - 45)
        isGreenBG = (bgG > 140 && bgR < bgG - 45 && bgB < bgG - 45)
    }

    @inline(__always)
    func bgDistance(_ r: Double, _ g: Double, _ b: Double) -> Double {
        let dr = r - bgR, dg = g - bgG, db = b - bgB
        return sqrt(dr * dr + dg * dg + db * db)
    }

    @inline(__always)
    func isChromaPixel(_ r: Double, _ g: Double, _ b: Double, tight: Bool) -> Bool {
        if isMagentaBG {
            let magStrength = min(r, b) - g
            let balance = abs(r - b)
            if tight {
                return (bgDistance(r, g, b) < 95.0 && magStrength > 55.0 && balance < 65.0)
            }
            return bgDistance(r, g, b) < 135.0 || (magStrength > 50.0 && balance < 85.0 && g < 165.0)
        } else if isGreenBG {
            let grnStrength = g - max(r, b)
            if tight {
                return (bgDistance(r, g, b) < 95.0 && grnStrength > 55.0)
            }
            return bgDistance(r, g, b) < 135.0 || (grnStrength > 50.0 && max(r, b) < 165.0)
        } else {
            // Solid neutral/white/dark fallback background
            return bgDistance(r, g, b) < (tight ? 28.0 : 52.0)
        }
    }

    // BFS border flood-fill
    var visited = [Bool](repeating: false, count: w * h)
    var isBG = [Bool](repeating: false, count: w * h)
    var queue = [Int]()
    queue.reserveCapacity(w * h / 2)

    func tryEnqueue(_ x: Int, _ y: Int) {
        let p = y * w + x
        if visited[p] { return }
        visited[p] = true
        let i = p * 4
        if out.data[i + 3] < 20 || isChromaPixel(Double(out.data[i]), Double(out.data[i + 1]), Double(out.data[i + 2]), tight: false) {
            isBG[p] = true
            queue.append(p)
        }
    }

    for x in 0..<w { tryEnqueue(x, 0); tryEnqueue(x, h - 1) }
    for y in 0..<h { tryEnqueue(0, y); tryEnqueue(w - 1, y) }

    var head = 0
    while head < queue.count {
        let p = queue[head]; head += 1
        let x = p % w
        let y = p / w
        if x > 0 { tryEnqueue(x - 1, y) }
        if x + 1 < w { tryEnqueue(x + 1, y) }
        if y > 0 { tryEnqueue(x, y - 1) }
        if y + 1 < h { tryEnqueue(x, y + 1) }
    }

    // Also clear enclosed pure chroma holes (e.g., inside tripod/handles) when strong chroma-key is present
    if isMagentaBG || isGreenBG {
        for p in 0..<(w * h) where !isBG[p] {
            let i = p * 4
            if isChromaPixel(Double(out.data[i]), Double(out.data[i + 1]), Double(out.data[i + 2]), tight: true) {
                isBG[p] = true
            }
        }
    }

    // Zero out confirmed background pixels
    for p in 0..<(w * h) where isBG[p] {
        let i = p * 4
        out.data[i] = 0; out.data[i + 1] = 0; out.data[i + 2] = 0; out.data[i + 3] = 0
    }

    // Edge feathering + chroma despill (3 passes on boundary ring to clean JPEG macroblock fringes)
    for pass in 0..<3 {
        let prevAlpha = (0..<(w * h)).map { out.data[$0 * 4 + 3] }
        for y in 0..<h {
            for x in 0..<w {
                let p = y * w + x
                let a = prevAlpha[p]
                if a == 0 { continue }
                // Count transparent 8-neighbors
                var nearEmpty = 0
                for dy in -1...1 {
                    let ny = y + dy
                    if ny < 0 || ny >= h { nearEmpty += 1; continue }
                    for dx in -1...1 where !(dx == 0 && dy == 0) {
                        let nx = x + dx
                        if nx < 0 || nx >= w || prevAlpha[ny * w + nx] < 24 {
                            nearEmpty += 1
                        }
                    }
                }
                if nearEmpty == 0 { continue }
                let i = p * 4
                var r = Double(out.data[i])
                var g = Double(out.data[i + 1])
                var b = Double(out.data[i + 2])
                var af = Double(a) / 255.0

                if isMagentaBG {
                    let spill = min(r, b) - g
                    if spill > 4.0 {
                        let factor = pass == 0 ? 1.0 : (pass == 1 ? 0.85 : 0.65)
                        r = max(0, r - spill * factor)
                        b = max(0, b - spill * factor)
                        g = min(255, g + spill * 0.12)
                        if pass == 0 && (spill > 24.0 || nearEmpty >= 5) {
                            let dist = bgDistance(Double(out.data[i]), Double(out.data[i + 1]), Double(out.data[i + 2]))
                            af *= min(1.0, max(0.0, (dist - 85.0) / 115.0))
                        } else if spill > 36.0 {
                            af *= 0.45
                        }
                    }
                } else if isGreenBG {
                    let spill = g - max(r, b)
                    if spill > 4.0 {
                        let factor = pass == 0 ? 1.0 : (pass == 1 ? 0.85 : 0.65)
                        g = max(0, g - spill * factor)
                        if pass == 0 && (spill > 24.0 || nearEmpty >= 5) {
                            let dist = bgDistance(Double(out.data[i]), Double(out.data[i + 1]), Double(out.data[i + 2]))
                            af *= min(1.0, max(0.0, (dist - 85.0) / 115.0))
                        } else if spill > 36.0 {
                            af *= 0.45
                        }
                    }
                } else if pass == 0 {
                    let dist = bgDistance(r, g, b)
                    if dist < 72.0 {
                        af *= max(0.0, (dist - 32.0) / 40.0)
                    }
                }

                // Kill isolated 1px dust specks (7 or 8 empty neighbors)
                if nearEmpty >= 7 && af < 0.75 { af = 0.0 }

                out.data[i]     = UInt8(max(0, min(255, Int(r.rounded()))))
                out.data[i + 1] = UInt8(max(0, min(255, Int(g.rounded()))))
                out.data[i + 2] = UInt8(max(0, min(255, Int(b.rounded()))))
                out.data[i + 3] = UInt8(max(0, min(255, Int((af * 255.0).rounded()))))
            }
        }
    }

    // Remove tiny disconnected islands (< 32 px) caused by JPEG artifacts
    var compVisited = [Bool](repeating: false, count: w * h)
    var stack = [Int]()
    for start in 0..<(w * h) {
        if compVisited[start] || out.data[start * 4 + 3] < 20 { continue }
        var members = [Int]()
        stack.removeAll(keepingCapacity: true)
        stack.append(start)
        compVisited[start] = true
        while let p = stack.popLast() {
            members.append(p)
            let x = p % w, y = p / w
            if x > 0 { let n = p - 1; if !compVisited[n] && out.data[n * 4 + 3] >= 20 { compVisited[n] = true; stack.append(n) } }
            if x + 1 < w { let n = p + 1; if !compVisited[n] && out.data[n * 4 + 3] >= 20 { compVisited[n] = true; stack.append(n) } }
            if y > 0 { let n = p - w; if !compVisited[n] && out.data[n * 4 + 3] >= 20 { compVisited[n] = true; stack.append(n) } }
            if y + 1 < h { let n = p + w; if !compVisited[n] && out.data[n * 4 + 3] >= 20 { compVisited[n] = true; stack.append(n) } }
        }
        if members.count < 32 {
            for p in members {
                let i = p * 4
                out.data[i] = 0; out.data[i + 1] = 0; out.data[i + 2] = 0; out.data[i + 3] = 0
            }
        }
    }

    return out
}

func trimAndFit(_ src: RGBAImage, targetW: Int, targetH: Int, pad: Int = 2, alignBottom: Bool = false) -> RGBAImage {
    let w = src.width, h = src.height
    var minX = w, minY = h, maxX = -1, maxY = -1
    for y in 0..<h {
        for x in 0..<w {
            if src.data[src.idx(x, y) + 3] > 20 {
                if x < minX { minX = x }
                if x > maxX { maxX = x }
                if y < minY { minY = y }
                if y > maxY { maxY = y }
            }
        }
    }
    if maxX < minX || maxY < minY {
        return RGBAImage(width: targetW, height: targetH)
    }
    let cropW = maxX - minX + 1
    let cropH = maxY - minY + 1
    var cropped = RGBAImage(width: cropW, height: cropH)
    for y in 0..<cropH {
        let srcOff = ((minY + y) * w + minX) * 4
        let dstOff = (y * cropW) * 4
        cropped.data[dstOff..<(dstOff + cropW * 4)] = src.data[srcOff..<(srcOff + cropW * 4)]
    }
    guard let cg = cropped.toCGImage() else { return RGBAImage(width: targetW, height: targetH) }

    let availW = CGFloat(max(1, targetW - pad * 2))
    let availH = CGFloat(max(1, targetH - pad * 2))
    let scale = min(availW / CGFloat(cropW), availH / CGFloat(cropH))
    let drawW = CGFloat(cropW) * scale
    let drawH = CGFloat(cropH) * scale
    let drawX = (CGFloat(targetW) - drawW) * 0.5
    let drawY = alignBottom ? (CGFloat(targetH) - CGFloat(pad) - drawH) : (CGFloat(targetH) - drawH) * 0.5

    var premul = [UInt8](repeating: 0, count: targetW * targetH * 4)
    let cs = CGColorSpaceCreateDeviceRGB()
    let bitmapInfo = CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue
    guard let ctx = CGContext(data: &premul, width: targetW, height: targetH, bitsPerComponent: 8, bytesPerRow: targetW * 4, space: cs, bitmapInfo: bitmapInfo) else {
        return RGBAImage(width: targetW, height: targetH)
    }
    ctx.interpolationQuality = .high
    // CGContext default bottom-left: convert top-left drawY to bottom-left
    let cgY = CGFloat(targetH) - drawY - drawH
    ctx.draw(cg, in: CGRect(x: drawX, y: cgY, width: drawW, height: drawH))
    guard let outCG = ctx.makeImage() else { return RGBAImage(width: targetW, height: targetH) }
    return RGBAImage.fromCGImage(outCG)
}

/// Exact-canvas high-quality resample preserving anchor coordinates (no trim/re-centering).
func resizeExact(_ src: RGBAImage, width targetW: Int, height targetH: Int) -> RGBAImage {
    guard let cg = src.toCGImage() else { return RGBAImage(width: targetW, height: targetH) }
    var premul = [UInt8](repeating: 0, count: targetW * targetH * 4)
    let cs = CGColorSpaceCreateDeviceRGB()
    let bitmapInfo = CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue
    guard let ctx = CGContext(data: &premul, width: targetW, height: targetH, bitsPerComponent: 8, bytesPerRow: targetW * 4, space: cs, bitmapInfo: bitmapInfo) else {
        return RGBAImage(width: targetW, height: targetH)
    }
    ctx.interpolationQuality = .high
    ctx.draw(cg, in: CGRect(x: 0, y: 0, width: targetW, height: targetH))
    guard let outCG = ctx.makeImage() else { return RGBAImage(width: targetW, height: targetH) }
    return RGBAImage.fromCGImage(outCG)
}

/// Exact sub-rectangle crop in top-left pixel coordinates.
func cropRect(_ src: RGBAImage, x: Int, y: Int, w: Int, h: Int) -> RGBAImage {
    let x0 = max(0, min(src.width - 1, x))
    let y0 = max(0, min(src.height - 1, y))
    let cw = max(1, min(w, src.width - x0))
    let ch = max(1, min(h, src.height - y0))
    var out = RGBAImage(width: cw, height: ch)
    for ry in 0..<ch {
        let srcOff = ((y0 + ry) * src.width + x0) * 4
        let dstOff = (ry * cw) * 4
        out.data[dstOff..<(dstOff + cw * 4)] = src.data[srcOff..<(srcOff + cw * 4)]
    }
    return out
}

/// Enforces exact pixel-for-pixel horizontal mirror symmetry by copying the right half
/// (x = width/2 .. width-1) mirrored onto the left half (x = 0 .. width/2-1).
func mirrorRightOntoLeft(_ src: RGBAImage) -> RGBAImage {
    let w = src.width, h = src.height
    let half = w / 2
    var out = src
    for y in 0..<h {
        for x in 0..<half {
            let si = src.idx(w - 1 - x, y)
            let di = out.idx(x, y)
            out.data[di]     = src.data[si]
            out.data[di + 1] = src.data[si + 1]
            out.data[di + 2] = src.data[si + 2]
            out.data[di + 3] = src.data[si + 3]
        }
    }
    return out
}

func rotate90CCW(_ src: RGBAImage) -> RGBAImage {
    let w = src.width, h = src.height
    var out = RGBAImage(width: h, height: w)
    for y in 0..<h {
        for x in 0..<w {
            let si = src.idx(x, y)
            let nx = y
            let ny = w - 1 - x
            let di = out.idx(nx, ny)
            out.data[di]     = src.data[si]
            out.data[di + 1] = src.data[si + 1]
            out.data[di + 2] = src.data[si + 2]
            out.data[di + 3] = src.data[si + 3]
        }
    }
    return out
}

func scaleRGB(_ src: RGBAImage, factor: Double) -> RGBAImage {
    var out = src
    for p in 0..<(src.width * src.height) {
        let i = p * 4
        if out.data[i + 3] == 0 { continue }
        out.data[i]     = UInt8(max(0, min(255, Int((Double(out.data[i]) * factor).rounded()))))
        out.data[i + 1] = UInt8(max(0, min(255, Int((Double(out.data[i + 1]) * factor).rounded()))))
        out.data[i + 2] = UInt8(max(0, min(255, Int((Double(out.data[i + 2]) * factor).rounded()))))
    }
    return out
}

/// Gentle Descendants value-parity shoulder & micro-weathering pass:
/// - Softly compresses bright matte highlights above lum > 170 (preserving emissive glows untouched).
/// - Gently lifts harsh pure-black comic ink (< 14) on opaque interior pixels to dark charcoal.
/// - Adds subtle painted-metal micro-grain (±2.5 luma) for cross-atlas finish cohesion.
/// Never applied to UI icons (`art_raw/ui/*.png`), neutral-white emissive masks, or plasma blade cutouts.
func applyDescendantsNormalization(_ src: RGBAImage, seed: UInt32 = 901, skipEmissiveProtect: Bool = false) -> RGBAImage {
    let w = src.width, h = src.height
    var out = src
    for y in 0..<h {
        for x in 0..<w {
            let i = out.idx(x, y)
            let a = Int(out.data[i + 3])
            if a < 12 { continue }
            var r = Double(out.data[i])
            var g = Double(out.data[i + 1])
            var b = Double(out.data[i + 2])
            let maxC = max(r, max(g, b))
            let minC = min(r, min(g, b))
            let sat = maxC > 1.0 ? (maxC - minC) / maxC : 0.0
            let lum = 0.299 * r + 0.587 * g + 0.114 * b

            // Preserve intentional glowing emissive pixels (cyan, emerald, violet, plasma)
            let isEmissive = !skipEmissiveProtect && sat > 0.28 && maxC > 95.0 &&
                ((g > r + 18.0 || b > r + 18.0) || (r > g + 16.0 && b > g + 16.0))
            if isEmissive { continue }

            // 1. Soft white-point shoulder above lum > 170 -> smoothly caps matte highlights <= ~180
            if lum > 170.0 {
                let excess = lum - 170.0
                let targetLum = 170.0 + 10.0 * tanh(excess / 38.0)
                let scale = targetLum / max(1.0, lum)
                r *= scale; g *= scale; b *= scale
            }

            // 2. Gentle pure-black comic ink lift on solid interior pixels
            if a >= 240 && lum < 14.0 {
                let lift = (14.0 - lum) * 0.35
                r += lift * 0.92; g += lift * 0.98; b += lift * 1.08
            }

            // 3. Subtle tactile painted-metal micro-grain on matte midtones
            if sat < 0.26 && lum >= 20.0 && lum <= 178.0 {
                let grain = (hash2D(x, y, seed) - 0.5) * 4.5
                r += grain; g += grain; b += grain
            }

            out.data[i]     = UInt8(max(0, min(255, Int(r.rounded()))))
            out.data[i + 1] = UInt8(max(0, min(255, Int(g.rounded()))))
            out.data[i + 2] = UInt8(max(0, min(255, Int(b.rounded()))))
        }
    }
    return out
}

/// Applies Barotrauma-native rounded dark-feathered joint overlap caps to horizontal ragdoll limb cuts
/// so elbows, knees, wrists, and ankles overlap organically when bending (eliminating flat guillotine seams).
func applyRoundedJointCaps(_ src: RGBAImage, roundTop: Bool, roundBottom: Bool, capFrac: Double = 0.13) -> RGBAImage {
    if !roundTop && !roundBottom { return src }
    let w = src.width, h = src.height
    var minY = h, maxY = -1
    var rowMinX = [Int](repeating: w, count: h)
    var rowMaxX = [Int](repeating: -1, count: h)
    for y in 0..<h {
        for x in 0..<w {
            if src.data[src.idx(x, y) + 3] > 20 {
                if y < minY { minY = y }
                if y > maxY { maxY = y }
                if x < rowMinX[y] { rowMinX[y] = x }
                if x > rowMaxX[y] { rowMaxX[y] = x }
            }
        }
    }
    if maxY <= minY { return src }
    let spanH = Double(maxY - minY + 1)
    let capPx = max(4.0, spanH * capFrac)

    // Reference widths slightly inside top & bottom cut boundaries
    let topRefY = min(maxY, minY + max(1, Int((capPx * 0.85).rounded())))
    let botRefY = max(minY, maxY - max(1, Int((capPx * 0.85).rounded())))
    let topCenterX = rowMaxX[topRefY] >= rowMinX[topRefY] ? Double(rowMinX[topRefY] + rowMaxX[topRefY]) * 0.5 : Double(w) * 0.5
    let topHalfW   = rowMaxX[topRefY] >= rowMinX[topRefY] ? max(4.0, Double(rowMaxX[topRefY] - rowMinX[topRefY] + 1) * 0.5) : Double(w) * 0.5
    let botCenterX = rowMaxX[botRefY] >= rowMinX[botRefY] ? Double(rowMinX[botRefY] + rowMaxX[botRefY]) * 0.5 : Double(w) * 0.5
    let botHalfW   = rowMaxX[botRefY] >= rowMinX[botRefY] ? max(4.0, Double(rowMaxX[botRefY] - rowMinX[botRefY] + 1) * 0.5) : Double(w) * 0.5

    var out = src
    for y in minY...maxY {
        let dyTop = Double(y - minY)
        let dyBot = Double(maxY - y)
        let inTop = roundTop && dyTop < capPx * 1.15
        let inBot = roundBottom && dyBot < capPx * 1.15
        if !inTop && !inBot { continue }

        for x in 0..<w {
            let i = out.idx(x, y)
            let a = Double(out.data[i + 3])
            if a < 4.0 { continue }

            var alphaMul = 1.0
            var aoShade = 1.0

            if inTop {
                let u = min(1.0, abs(Double(x) - topCenterX) / max(1.0, topHalfW))
                let arcY = capPx * (1.0 - sqrt(max(0.0, 1.0 - u * u)))
                let dist = dyTop - arcY
                if dist < 0.0 {
                    alphaMul *= max(0.0, min(1.0, 1.0 + dist / 1.8))
                }
                let aoT = max(0.0, min(1.0, dist / max(1.0, capPx * 0.95)))
                aoShade = min(aoShade, 0.72 + 0.28 * aoT)
            }
            if inBot {
                let u = min(1.0, abs(Double(x) - botCenterX) / max(1.0, botHalfW))
                let arcY = capPx * (1.0 - sqrt(max(0.0, 1.0 - u * u)))
                let dist = dyBot - arcY
                if dist < 0.0 {
                    alphaMul *= max(0.0, min(1.0, 1.0 + dist / 1.8))
                }
                let aoT = max(0.0, min(1.0, dist / max(1.0, capPx * 0.95)))
                aoShade = min(aoShade, 0.72 + 0.28 * aoT)
            }

            if alphaMul <= 0.01 {
                out.data[i] = 0; out.data[i + 1] = 0; out.data[i + 2] = 0; out.data[i + 3] = 0
            } else {
                out.data[i]     = UInt8(max(0, min(255, Int((Double(out.data[i]) * aoShade).rounded()))))
                out.data[i + 1] = UInt8(max(0, min(255, Int((Double(out.data[i + 1]) * aoShade).rounded()))))
                out.data[i + 2] = UInt8(max(0, min(255, Int((Double(out.data[i + 2]) * aoShade).rounded()))))
                out.data[i + 3] = UInt8(max(0, min(255, Int((a * alphaMul).rounded()))))
            }
        }
    }
    return out
}

func composeFoldedSuit(torsoSide: RGBAImage, helmet: RGBAImage) -> RGBAImage {
    // Compact folded diving suit bundle (160x120):
    // horizontal armored torso+backpack carapace resting cleanly on the deck with helmet perched snugly atop the collar
    var out = RGBAImage(width: 160, height: 120)
    let torsoHoriz = trimAndFit(rotate90CCW(torsoSide), targetW: 138, targetH: 78, pad: 1)
    let helmFit    = trimAndFit(helmet, targetW: 74, targetH: 74, pad: 1)
    blit(torsoHoriz, into: &out, x: 11, y: 40)
    blit(helmFit,    into: &out, x: 22, y: 2)
    return out
}

func rotateImage(_ src: RGBAImage, degrees: CGFloat) -> RGBAImage {
    let rad = degrees * .pi / 180.0
    let c = abs(cos(rad)), s = abs(sin(rad))
    let nw = max(1, Int(ceil(CGFloat(src.width) * c + CGFloat(src.height) * s)))
    let nh = max(1, Int(ceil(CGFloat(src.width) * s + CGFloat(src.height) * c)))
    guard let cg = src.toCGImage() else { return RGBAImage(width: nw, height: nh) }
    return renderTopLeft(width: nw, height: nh) { ctx in
        ctx.translateBy(x: CGFloat(nw) * 0.5, y: CGFloat(nh) * 0.5)
        ctx.rotate(by: rad)
        // Flip Y back so CGImage draws right-side-up inside top-left context
        ctx.scaleBy(x: 1, y: -1)
        ctx.draw(cg, in: CGRect(x: -CGFloat(src.width) * 0.5, y: -CGFloat(src.height) * 0.5, width: CGFloat(src.width), height: CGFloat(src.height)))
    }
}

func composeVerticalLockerSuit(
    helmet: RGBAImage,
    torsoSide: RGBAImage,
    waistSide: RGBAImage,
    armSide: RGBAImage,
    legSide: RGBAImage
) -> RGBAImage {
    // Vanilla-style 76x192 side-profile hanging diving suit (matches DivingSuit_Item.png 181,0,75,193):
    // right-facing helmet atop collar, side torso + waist, knee folded backward into tucked boot, hanging arm in front
    var out = RGBAImage(width: 76, height: 192)

    let thighPart = cropFraction(legSide, yStart: 0.00, yEnd: 0.56)
    let shinPart  = cropFraction(legSide, yStart: 0.42, yEnd: 0.84)
    let bootPart  = cropFraction(legSide, yStart: 0.76, yEnd: 1.00)

    // Knee bends backward into a vertically tucked boot (sole facing left behind lower leg, like vanilla)
    let bootTucked = trimAndFit(scaleRGB(rotateImage(bootPart, degrees: 90), factor: 0.84), targetW: 32, targetH: 52, pad: 0)
    let shinFolded = trimAndFit(scaleRGB(rotateImage(shinPart, degrees: 22), factor: 0.86), targetW: 40, targetH: 58, pad: 0)
    let thighFit   = trimAndFit(scaleRGB(thighPart, factor: 0.90), targetW: 44, targetH: 64, pad: 0)
    let waistFit   = trimAndFit(waistSide, targetW: 52, targetH: 34, pad: 0)
    let torsoFit   = trimAndFit(torsoSide, targetW: 64, targetH: 88, pad: 0)
    let armFit     = trimAndFit(armSide, targetW: 44, targetH: 122, pad: 0)
    let helmFit    = trimAndFit(helmet, targetW: 60, targetH: 60, pad: 0)

    blit(bootTucked, into: &out, x: 4,  y: 116)
    blit(shinFolded, into: &out, x: 18, y: 126)
    blit(thighFit,   into: &out, x: 20, y: 112)
    blit(waistFit,   into: &out, x: 16, y: 100)
    blit(torsoFit,   into: &out, x: 8,  y: 44)
    blit(armFit,     into: &out, x: 18, y: 50)
    blit(helmFit,    into: &out, x: 12, y: 2)
    return out
}

func composeHorizontalLockerSuit(
    helmet: RGBAImage,
    torsoSide: RGBAImage,
    waistSide: RGBAImage,
    armSide: RGBAImage,
    legSide: RGBAImage
) -> RGBAImage {
    // Vanilla-style 224x64 horizontal locker shelf layout (matches DivingSuit_Item.png 0,193,230,63):
    // upright right-facing helmet on left + compact folded side-profile suit bundle on right
    var out = RGBAImage(width: 224, height: 64)

    let helmFit = trimAndFit(helmet, targetW: 58, targetH: 58, pad: 1, alignBottom: true)
    let torsoH  = trimAndFit(rotate90CCW(torsoSide), targetW: 96, targetH: 54, pad: 0)
    let waistH  = trimAndFit(scaleRGB(rotate90CCW(waistSide), factor: 0.90), targetW: 38, targetH: 48, pad: 0)
    let legH    = trimAndFit(scaleRGB(rotate90CCW(cropFraction(legSide, yStart: 0.30, yEnd: 1.0)), factor: 0.86), targetW: 96, targetH: 48, pad: 0)
    let armH    = trimAndFit(rotate90CCW(armSide), targetW: 112, targetH: 38, pad: 0)

    blit(helmFit, into: &out, x: 2,   y: 4)
    blit(legH,    into: &out, x: 122, y: 13)
    blit(waistH,  into: &out, x: 126, y: 10)
    blit(torsoH,  into: &out, x: 70,  y: 5)
    blit(armH,    into: &out, x: 82,  y: 22)
    return out
}

func composeLockerWindowSprite(
    standing: RGBAImage,
    bustDrawW: CGFloat,
    helmetTopY: CGFloat,
    armorGamma: Double,
    armorDarken: Double,
    topGlowHex: UInt32,
    midDarkHex: UInt32,
    botMistHex: UInt32,
    rimHex: UInt32,
    tintHex: UInt32,
    seed: UInt32
) -> RGBAImage {
    // Vanilla-authentic 80x208 backlit locker window panel (matches containers.png / pucs.png / slipsuit.png):
    // 1. Macro bust close-up (helmet ~52-54px wide near top, shoulders softly clipping side edges, ZERO hands/waist/legs/boots).
    // 2. Vanilla U-shaped backlit lighting: bright top lamp + crown halo -> dark recessed mid-chamber -> bright glowing bottom mist.
    // 3. Organic arched mist dissolve across mid-chest (y~86..148) into pure luminous frosted vapor in lower third.
    let W = 80, H = 208

    @inline(__always)
    func smoothstep(_ e0: Double, _ e1: Double, _ x: Double) -> Double {
        let t = max(0.0, min(1.0, (x - e0) / max(1e-6, e1 - e0)))
        return t * t * (3.0 - 2.0 * t)
    }

    // Crop trimmed standing silhouette and scale to bust close-up width
    var suitLayer = RGBAImage(width: W, height: H)
    let sw = standing.width, sh = standing.height
    var minX = sw, minY = sh, maxX = -1, maxY = -1
    for y in 0..<sh {
        for x in 0..<sw {
            if standing.data[standing.idx(x, y) + 3] > 20 {
                if x < minX { minX = x }
                if x > maxX { maxX = x }
                if y < minY { minY = y }
                if y > maxY { maxY = y }
            }
        }
    }
    if maxX >= minX && maxY >= minY {
        let cw = maxX - minX + 1, ch = maxY - minY + 1
        var cropped = RGBAImage(width: cw, height: ch)
        for y in 0..<ch {
            let sOff = ((minY + y) * sw + minX) * 4
            let dOff = (y * cw) * 4
            cropped.data[dOff..<(dOff + cw * 4)] = standing.data[sOff..<(sOff + cw * 4)]
        }
        if let cg = cropped.toCGImage() {
            let scale = bustDrawW / CGFloat(cw)
            let drawH = CGFloat(ch) * scale
            let drawX = (CGFloat(W) - bustDrawW) * 0.5
            let drawY = helmetTopY
            suitLayer = renderTopLeft(width: W, height: H) { ctx in
                ctx.saveGState()
                ctx.translateBy(x: 0, y: drawY * 2 + drawH)
                ctx.scaleBy(x: 1, y: -1)
                ctx.draw(cg, in: CGRect(x: drawX, y: drawY, width: bustDrawW, height: drawH))
                ctx.restoreGState()
            }
        }
    }

    func rgb(_ hex: UInt32) -> (Double, Double, Double) {
        (Double((hex >> 16) & 0xFF), Double((hex >> 8) & 0xFF), Double(hex & 0xFF))
    }
    let (topR, topG, topB) = rgb(topGlowHex)
    let (midR, midG, midB) = rgb(midDarkHex)
    let (botR, botG, botB) = rgb(botMistHex)
    let (rimR, rimG, rimB) = rgb(rimHex)
    let (tntR, tntG, tntB) = rgb(tintHex)

    // 1. Backlit U-shaped chamber backdrop + soft recessed back-wall hints behind helmet
    var panel = renderTopLeft(width: W, height: H) { ctx in
        let outerRect = CGRect(x: 0.5, y: 0.5, width: CGFloat(W - 1), height: CGFloat(H - 1))
        let clipPath = CGPath(roundedRect: outerRect, cornerWidth: 4.5, cornerHeight: 4.5, transform: nil)
        ctx.saveGState()
        ctx.addPath(clipPath)
        ctx.clip()

        // Smooth U-shaped vertical glow: bright top backlight -> deeper recessed mid-chamber -> rich glowing bottom mist
        let bgGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [
                hexColor(topGlowHex, 1.0),
                hexColor(midDarkHex, 1.0),
                hexColor(botMistHex, 1.0),
                hexColor(botMistHex, 1.0),
            ] as CFArray,
            locations: [0.0, 0.44, 0.84, 1.0]
        )!
        ctx.drawLinearGradient(bgGrad, start: CGPoint(x: 0, y: 0), end: CGPoint(x: 0, y: CGFloat(H)), options: [])

        // Very soft recessed locker interior wall panels behind helmet (subtle industrial texture, no hard borders)
        ctx.setFillColor(hexColor(midDarkHex, 0.13))
        ctx.fill(CGRect(x: 4, y: 5, width: 13, height: 64))
        ctx.fill(CGRect(x: CGFloat(W - 17), y: 5, width: 13, height: 64))
        ctx.setFillColor(hexColor(rimHex, 0.14))
        ctx.fill(CGRect(x: 20, y: 5, width: CGFloat(W - 40), height: 24))
        ctx.fill(CGRect(x: 6, y: 34, width: CGFloat(W - 12), height: 2))

        // Bright crown backlight bloom centered behind helmet dome
        let bloomGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [hexColor(rimHex, 0.60), hexColor(topGlowHex, 0.24), hexColor(midDarkHex, 0.0)] as CFArray,
            locations: [0.0, 0.46, 1.0]
        )!
        ctx.drawRadialGradient(
            bloomGrad,
            startCenter: CGPoint(x: CGFloat(W) * 0.5, y: 26),
            startRadius: 2,
            endCenter: CGPoint(x: CGFloat(W) * 0.5, y: 26),
            endRadius: 52,
            options: []
        )
        ctx.restoreGState()
    }

    // 2. Composite suit bust with Barotrauma-gritty contrast, multiplicative glass tint, 3D side shading & arched mist fade
    for y in 1..<(H - 1) {
        let fy = Double(y) / Double(H - 1)
        let bgR: Double, bgG: Double, bgB: Double
        if fy < 0.44 {
            let t = fy / 0.44
            bgR = topR * (1 - t) + midR * t
            bgG = topG * (1 - t) + midG * t
            bgB = topB * (1 - t) + midB * t
        } else {
            let t = min(1.0, (fy - 0.44) / 0.42)
            bgR = midR * (1 - t) + botR * t
            bgG = midG * (1 - t) + botG * t
            bgB = midB * (1 - t) + botB * t
        }

        for x in 1..<(W - 1) {
            let pi = panel.idx(x, y)
            if panel.data[pi + 3] < 20 { continue }

            let fx = (Double(x) - Double(W - 1) * 0.5) / (Double(W - 1) * 0.5) // -1..+1
            let edgeDist = abs(fx)

            // Organic frosted-vapor & subtle vertical grain texture matching vanilla containers.png
            let nVapor = fbm(Double(x) * 0.075, Double(y) * 0.045, seed)
            let nFine  = smoothNoise(Double(x) * 0.18, Double(y) * 0.09, seed &+ 31)

            var dr = Double(panel.data[pi])
            var dg = Double(panel.data[pi + 1])
            var db = Double(panel.data[pi + 2])
            let vaporDelta = (nVapor - 0.5) * 24.0 + (nFine - 0.5) * 9.0
            dr = max(0, min(255, dr + vaporDelta * (0.35 + 0.50 * fy)))
            dg = max(0, min(255, dg + vaporDelta * (0.35 + 0.50 * fy)))
            db = max(0, min(255, db + vaporDelta * (0.35 + 0.50 * fy)))

            // Subtle mid-chamber recessed flank shading (y=56..148) so suit torso pops in 3D depth
            if y > 54 && y < 154 {
                let yBand = sin(Double(y - 54) / 100.0 * Double.pi)
                let flankDark = pow(edgeDist, 1.6) * yBand * 0.34
                dr *= (1.0 - flankDark)
                dg *= (1.0 - flankDark)
                db *= (1.0 - flankDark)
            }

            let si = suitLayer.idx(x, y)
            let sa = Double(suitLayer.data[si + 3]) / 255.0

            if sa > 0.01 {
                // Arched mist dissolve: flanks dissolve slightly higher than center chest, fully dissolved by y~148-152
                let fadeStart = 84.0 - edgeDist * edgeDist * 16.0 + (nVapor - 0.5) * 10.0
                let fadeEnd   = 150.0 - edgeDist * edgeDist * 20.0 + (nVapor - 0.5) * 12.0
                let mistFade  = 0.96 * (1.0 - smoothstep(fadeStart, fadeEnd, Double(y)))

                if mistFade > 0.002 {
                    let rawR = Double(suitLayer.data[si]) / 255.0
                    let rawG = Double(suitLayer.data[si + 1]) / 255.0
                    let rawB = Double(suitLayer.data[si + 2]) / 255.0
                    let maxC = max(rawR, max(rawG, rawB))
                    let minC = min(rawR, min(rawG, rawB))
                    let sat = maxC > 0.01 ? (maxC - minC) / maxC : 0.0

                    // Smooth emissive/visor preservation (avoids any harsh cutoff on bright curved visor glints)
                    let satW = smoothstep(0.18, 0.44, sat) * smoothstep(0.30, 0.56, maxC)
                    let visorGlintW = smoothstep(0.66, 0.88, maxC) * smoothstep(0.02, 0.14, max(rawB, rawG) - rawR)
                    let emW = max(satW, visorGlintW)

                    let gPow   = armorGamma * (1.0 - emW) + 0.94 * emW
                    let scaleC = armorDarken * (1.0 - emW) + 1.04 * emW
                    var sr = pow(max(0.0, rawR), gPow) * scaleC * 255.0
                    var sg = pow(max(0.0, rawG), gPow) * scaleC * 255.0
                    var sb = pow(max(0.0, rawB), gPow) * scaleC * 255.0

                    // Cylindrical 3D locker shading (darker around shoulder flanks, subtle backlight on helmet crown)
                    let cylShade = 1.0 - pow(edgeDist, 1.8) * (y > 46 ? 0.38 : 0.14)
                    sr *= cylShade; sg *= cylShade; sb *= cylShade

                    if y < 44 {
                        let rimBoost = (1.0 - Double(y) / 44.0) * 0.16 * (1.0 - 0.6 * emW)
                        sr += rimR * rimBoost
                        sg += rimG * rimBoost
                        sb += rimB * rimBoost
                    }

                    // Multiplicative tinted-glass filter (keeps armor crevices deep and crisp)
                    let mulStrength = 0.40 * (1.0 - emW) + 0.16 * emW
                    let mr = sr * (1.0 - mulStrength + mulStrength * (tntR / 255.0))
                    let mg = sg * (1.0 - mulStrength + mulStrength * (tntG / 255.0))
                    let mb = sb * (1.0 - mulStrength + mulStrength * (tntB / 255.0))

                    // Subtle atmospheric depth veil increasing smoothly downward into mist
                    let baseVeil = 0.10 + 0.28 * smoothstep(0.20, 0.78, fy)
                    let veil = baseVeil * (1.0 - 0.55 * emW)
                    let fr = mr * (1.0 - veil) + bgR * veil
                    let fg = mg * (1.0 - veil) + bgG * veil
                    let fb = mb * (1.0 - veil) + bgB * veil

                    let a = sa * mistFade
                    dr = fr * a + dr * (1.0 - a)
                    dg = fg * a + dg * (1.0 - a)
                    db = fb * a + db * (1.0 - a)
                }
            }

            // Smooth rising luminous colored mist across the lower half (no dark chasm, no pale bottom bar)
            if y > 94 {
                let tBot = smoothstep(94.0, 178.0, Double(y))
                let mistLayer = tBot * (0.64 + 0.14 * nVapor)
                let mr = botR * (0.93 + 0.14 * nVapor)
                let mg = botG * (0.93 + 0.14 * nVapor)
                let mb = botB * (0.93 + 0.14 * nVapor)
                dr = dr * (1.0 - mistLayer) + mr * mistLayer
                dg = dg * (1.0 - mistLayer) + mg * mistLayer
                db = db * (1.0 - mistLayer) + mb * mistLayer
            }

            panel.data[pi]     = UInt8(max(0, min(255, Int(dr.rounded()))))
            panel.data[pi + 1] = UInt8(max(0, min(255, Int(dg.rounded()))))
            panel.data[pi + 2] = UInt8(max(0, min(255, Int(db.rounded()))))
        }
    }

    // 3. Vanilla-style top fluorescent lamp bar (y=2) + thin 1px dark tinted gasket (no cartoon stripes or bottom bar)
    let overlay = renderTopLeft(width: W, height: H) { ctx in
        let outerRect = CGRect(x: 0.5, y: 0.5, width: CGFloat(W - 1), height: CGFloat(H - 1))
        let clipPath = CGPath(roundedRect: outerRect, cornerWidth: 4.5, cornerHeight: 4.5, transform: nil)
        ctx.saveGState()
        ctx.addPath(clipPath)
        ctx.clip()

        // Crisp white-tinted top fluorescent interior light strip (matching vanilla containers.png / pucs.png y=2)
        let lampGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [cgColor(1.0, 1.0, 1.0, 0.84), hexColor(rimHex, 0.30), hexColor(rimHex, 0.0)] as CFArray,
            locations: [0.0, 0.35, 1.0]
        )!
        ctx.drawLinearGradient(lampGrad, start: CGPoint(x: 0, y: 1.5), end: CGPoint(x: 0, y: 10.0), options: [])
        ctx.restoreGState()

        // Thin 1px dark tinted outer gasket matching vanilla pucs.png / slipsuit.png
        ctx.setStrokeColor(hexColor(midDarkHex, 0.88))
        ctx.setLineWidth(1.0)
        ctx.addPath(clipPath)
        ctx.strokePath()
    }
    blit(overlay, into: &panel, x: 0, y: 0)
    return panel
}

func makeNeutralWhiteEmissive(_ src: RGBAImage, accentHex: UInt32) -> RGBAImage {
    let glow = makeEmissiveGlow(src, accentHex: accentHex)
    var out = glow
    for p in 0..<(out.width * out.height) {
        let i = p * 4
        let a = Double(out.data[i + 3])
        if a <= 0 { continue }
        let luma = (0.299 * Double(out.data[i]) + 0.587 * Double(out.data[i + 1]) + 0.114 * Double(out.data[i + 2])) / 255.0
        let newA = UInt8(max(0, min(255, Int((a * (0.45 + 0.55 * luma)).rounded()))))
        out.data[i] = 255; out.data[i + 1] = 255; out.data[i + 2] = 255; out.data[i + 3] = newA
    }
    return out
}

func splitBladeHiltAndWhitePlasma(_ bladeFitted: RGBAImage) -> (hiltOnly: RGBAImage, whitePlasma: RGBAImage) {
    let w = bladeFitted.width, h = bladeFitted.height
    var minX = w, maxX = -1
    for y in 0..<h {
        for x in 0..<w {
            if bladeFitted.data[bladeFitted.idx(x, y) + 3] > 20 {
                if x < minX { minX = x }
                if x > maxX { maxX = x }
            }
        }
    }
    let splitX = maxX >= minX ? minX + Int(Double(maxX - minX + 1) * 0.375) : (w * 38 / 100)
    var hilt = bladeFitted
    var mask = RGBAImage(width: w, height: h)
    for y in 0..<h {
        for x in 0..<w {
            let i = bladeFitted.idx(x, y)
            let a = Int(bladeFitted.data[i + 3])
            if a == 0 { continue }
            let r = Double(bladeFitted.data[i])
            let g = Double(bladeFitted.data[i + 1])
            let b = Double(bladeFitted.data[i + 2])
            let maxC = max(r, max(g, b))
            let minC = min(r, min(g, b))
            let sat = maxC > 1 ? (maxC - minC) / maxC : 0
            let luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0

            if x >= splitX {
                // Strip baked cyan plasma completely from base sprite; preserve crisp neutral white silhouette in emissive mask
                hilt.data[i] = 0; hilt.data[i + 1] = 0; hilt.data[i + 2] = 0; hilt.data[i + 3] = 0
                let maskA = UInt8(max(0, min(255, Int((Double(a) * (0.55 + 0.45 * luma)).rounded()))))
                mask.data[i] = 255; mask.data[i + 1] = 255; mask.data[i + 2] = 255; mask.data[i + 3] = maskA
            } else if sat > 0.16 && maxC > 90 && (b > r + 10 || g > r + 10) {
                // Emitter collar cyan ring -> neutral dark recessed steel when unpowered, white mask when powered
                let darkGray = UInt8(max(18, min(86, Int((luma * 255.0 * 0.42).rounded()))))
                hilt.data[i] = darkGray; hilt.data[i + 1] = darkGray; hilt.data[i + 2] = UInt8(min(94, Int(darkGray) + 4))
                let maskA = UInt8(max(0, min(255, Int((Double(a) * min(1.0, sat * 1.9)).rounded()))))
                mask.data[i] = 255; mask.data[i + 1] = 255; mask.data[i + 2] = 255; mask.data[i + 3] = maskA
            }
        }
    }
    return (hilt, mask)
}

func splitArcHousingAndWhiteGlow(_ arcFitted: RGBAImage) -> (housingOnly: RGBAImage, whiteGlow: RGBAImage) {
    let w = arcFitted.width, h = arcFitted.height
    var minX = w, maxX = -1
    for y in 0..<h {
        for x in 0..<w {
            if arcFitted.data[arcFitted.idx(x, y) + 3] > 20 {
                if x < minX { minX = x }
                if x > maxX { maxX = x }
            }
        }
    }
    let prongStartX = maxX >= minX ? minX + Int(Double(maxX - minX + 1) * 0.71) : (w * 71 / 100)
    var housing = arcFitted
    var mask = RGBAImage(width: w, height: h)
    for y in 0..<h {
        for x in 0..<w {
            let i = arcFitted.idx(x, y)
            let a = Int(arcFitted.data[i + 3])
            if a == 0 { continue }
            let r = Double(arcFitted.data[i])
            let g = Double(arcFitted.data[i + 1])
            let b = Double(arcFitted.data[i + 2])
            let maxC = max(r, max(g, b))
            let minC = min(r, min(g, b))
            let sat = maxC > 1 ? (maxC - minC) / maxC : 0
            let luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0

            let isBlueVioletOrCyanGlow = (maxC > 110 && (b > r + 18 || b > g + 22 || (r > g + 20 && b > g + 20)))
            let isBrightProngArc = (x >= prongStartX && (isBlueVioletOrCyanGlow || (luma > 0.72 && b >= r - 6)))
            if isBrightProngArc {
                // Remove baked lightning arcs from open gap between emitter prongs; move to neutral white emissive mask
                housing.data[i] = 0; housing.data[i + 1] = 0; housing.data[i + 2] = 0; housing.data[i + 3] = 0
                let maskA = UInt8(max(0, min(255, Int((Double(a) * (0.50 + 0.50 * luma)).rounded()))))
                mask.data[i] = 255; mask.data[i + 1] = 255; mask.data[i + 2] = 255; mask.data[i + 3] = maskA
            } else if isBlueVioletOrCyanGlow && sat > 0.22 {
                // Desaturate left fuel-chamber window glow into dark unpowered glass; add white emissive mask
                let darkGlass = UInt8(max(20, min(88, Int((luma * 255.0 * 0.40).rounded()))))
                housing.data[i] = darkGlass; housing.data[i + 1] = darkGlass; housing.data[i + 2] = UInt8(min(96, Int(darkGlass) + 4))
                let maskA = UInt8(max(0, min(255, Int((Double(a) * min(1.0, sat * 1.8)).rounded()))))
                mask.data[i] = 255; mask.data[i + 1] = 255; mask.data[i + 2] = 255; mask.data[i + 3] = maskA
            }
        }
    }
    return (housing, mask)
}

func splitBreachSealHousingAndWhiteLens(_ fitted: RGBAImage) -> (housingOnly: RGBAImage, whiteLens: RGBAImage) {
    let w = fitted.width, h = fitted.height
    func smooth(_ e0: Double, _ e1: Double, _ x: Double) -> Double {
        let t = max(0.0, min(1.0, (x - e0) / (e1 - e0)))
        return t * t * (3.0 - 2.0 * t)
    }

    // Locate the circular neon-green lens center & radius inside the central hub
    var minX = w, maxX = -1, minY = h, maxY = -1
    let midX = w / 2, midY = h / 2
    for y in max(0, midY - 24)..<min(h, midY + 24) {
        for x in max(0, midX - 24)..<min(w, midX + 24) {
            let i = fitted.idx(x, y)
            let a = Int(fitted.data[i + 3])
            if a < 200 { continue }
            let r = Int(fitted.data[i])
            let g = Int(fitted.data[i + 1])
            if g > 170 && g > r + 40 {
                if x < minX { minX = x }
                if x > maxX { maxX = x }
                if y < minY { minY = y }
                if y > maxY { maxY = y }
            }
        }
    }
    let cx = maxX >= minX ? Double(minX + maxX) * 0.5 : Double(w) * 0.5
    let cy = maxY >= minY ? Double(minY + maxY) * 0.5 : Double(h) * 0.5
    let rGlass = maxX >= minX
        ? max(14.0, min(17.0, 0.24 * Double((maxX - minX) + (maxY - minY))))
        : 15.6

    var housing = fitted
    var mask = RGBAImage(width: w, height: h)

    let rCore = rGlass - 0.2
    let rLip  = rCore + 1.0
    let rBloomEnd = rGlass + 4.8

    for y in 0..<h {
        for x in 0..<w {
            let i = fitted.idx(x, y)
            let a = Int(fitted.data[i + 3])
            if a == 0 { continue }
            let dx = Double(x) - cx
            let dy = Double(y) - cy
            let d  = hypot(dx, dy)

            // Leave white ceramic plates, latches, dark steel brackets, and brass conduits completely untouched
            if d > 27.5 { continue }

            let r = Double(fitted.data[i])
            let g = Double(fitted.data[i + 1])
            let b = Double(fitted.data[i + 2])

            // Extract original crisp upper-left curved glass specular reflection (distinct from center LED hotspot)
            let expectedLensR = 46.0 + 132.0 * exp(-pow(d / 6.2, 2.0))
            let glint = (dx < 1.5 && dy < 1.5 && d >= 4.0 && d <= rGlass - 0.8)
                ? min(1.0, max(0.0, (r - expectedLensR - 22.0) / 105.0))
                : 0.0

            // 1. Dark smoked unpowered slate glass (~RGB(28,34,38) with subtle convex falloff + crisp specular glint)
            let u = min(1.0, d / max(1.0, rGlass))
            let dome = 1.0 - 0.36 * u * u
            let glassR = 32.0 * dome + 58.0 * glint
            let glassG = 39.0 * dome + 68.0 * glint
            let glassB = 44.0 * dome + 76.0 * glint

            // 2. Neutralized cool gunmetal steel for concentric bezel ring (strips baked green reflection)
            let steelLum = r * 0.72 + min(g, b) * 0.28
            let lipDim = 0.74 + 0.22 * smooth(rGlass, rGlass + 4.0, d)
            let sl = steelLum * lipDim
            let steelR = sl * 0.90
            let steelG = sl * 0.99
            let steelB = sl * 1.08

            var outR = r, outG = g, outB = b
            if d <= rGlass - 0.4 {
                outR = glassR; outG = glassG; outB = glassB
            } else if d <= rGlass + 1.0 {
                let t = smooth(rGlass - 0.4, rGlass + 1.0, d)
                outR = glassR * (1.0 - t) + steelR * t
                outG = glassG * (1.0 - t) + steelG * t
                outB = glassB * (1.0 - t) + steelB * t
            } else if d <= 22.6 && (d <= 21.5 || r < 145.0) {
                let wBezel = (r >= 135.0) ? smooth(22.6, 21.4, d) : 1.0
                outR = r * (1.0 - wBezel) + steelR * wBezel
                outG = g * (1.0 - wBezel) + steelG * wBezel
                outB = b * (1.0 - wBezel) + steelB * wBezel
            } else if d > 21.5 && r >= 120.0 && g > r + 9.0 {
                // Despill faint green glow halo on the white ceramic ring hugging the bezel
                let excess = max(0.0, (g - r) - 8.0)
                let wSpill = smooth(27.5, 22.2, d)
                outR = min(255.0, r + excess * 0.48 * wSpill)
                outG = max(0.0, g - excess * 0.36 * wSpill)
                outB = b
            }

            housing.data[i]     = UInt8(max(0, min(255, Int(outR.rounded()))))
            housing.data[i + 1] = UInt8(max(0, min(255, Int(outG.rounded()))))
            housing.data[i + 2] = UInt8(max(0, min(255, Int(outB.rounded()))))

            // 3. Pure neutral-white (255, 255, 255, A) circular lens disc + soft ~4px radial bloom halo
            var maskAlpha = 0.0
            if d <= rCore {
                let uCore = d / max(1.0, rCore)
                maskAlpha = min(255.0, (252.0 - 20.0 * pow(uCore, 2.2)) + 10.0 * glint)
            } else if d <= rLip {
                let t = smooth(rCore, rLip, d)
                maskAlpha = 232.0 * (1.0 - t) + 160.0 * t
            } else if d <= rBloomEnd {
                let t = (d - rLip) / max(0.1, rBloomEnd - rLip)
                maskAlpha = 160.0 * pow(max(0.0, 1.0 - t), 2.1)
            }

            let finalA = UInt8(max(0, min(255, Int((maskAlpha * Double(a) / 255.0).rounded()))))
            if finalA > 0 {
                mask.data[i]     = 255
                mask.data[i + 1] = 255
                mask.data[i + 2] = 255
                mask.data[i + 3] = finalA
            }
        }
    }
    return (housing, mask)
}

/// Splits cyan hardlight emitter optics/slits/rings on Turret-Mounted Bastion Shield attachments
/// into (1) an unpowered dark-smoked-glass hardware base sprite and (2) a pure neutral-white
/// (255,255,255,A) emissive mask with soft radial bloom for dynamic ApplyBaroHardlightPalette tinting.
func splitTurretAddonBaseAndWhiteEmissive(_ fitted: RGBAImage) -> (unpoweredBase: RGBAImage, whiteEmissive: RGBAImage) {
    let w = fitted.width, h = fitted.height
    let n = w * h

    var isEmitter = [Bool](repeating: false, count: n)
    var queue = [Int]()
    queue.reserveCapacity(n / 8)

    // Pass 1: Seed with unmistakable glowing cyan emitter pixels (never steel, copper/brass, or dark plum)
    for p in 0..<n {
        let i = p * 4
        let a = Int(fitted.data[i + 3])
        if a < 24 { continue }
        let r = Double(fitted.data[i])
        let g = Double(fitted.data[i + 1])
        let b = Double(fitted.data[i + 2])
        let maxC = max(r, max(g, b))
        let minC = min(r, min(g, b))
        let sat = maxC > 1.0 ? (maxC - minC) / maxC : 0.0
        if maxC > 68.0 && sat > 0.24 && g > r + 18.0 && b > r + 16.0 {
            isEmitter[p] = true
            queue.append(p)
        }
    }

    // Pass 2: BFS-grow into contiguous softer cyan borders and hot white-cyan lens center specular cores
    var head = 0
    while head < queue.count {
        let p = queue[head]; head += 1
        let x = p % w, y = p / w
        for dy in -1...1 {
            let ny = y + dy
            if ny < 0 || ny >= h { continue }
            for dx in -1...1 where !(dx == 0 && dy == 0) {
                let nx = x + dx
                if nx < 0 || nx >= w { continue }
                let np = ny * w + nx
                if isEmitter[np] { continue }
                let ni = np * 4
                if fitted.data[ni + 3] < 20 { continue }
                let r = Double(fitted.data[ni])
                let g = Double(fitted.data[ni + 1])
                let b = Double(fitted.data[ni + 2])
                let maxC = max(r, max(g, b))
                let minC = min(r, min(g, b))
                let sat = maxC > 1.0 ? (maxC - minC) / maxC : 0.0
                let luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0
                let isSoftCyan = (maxC > 58.0 && sat > 0.18 && g > r + 14.0 && b > r + 12.0)
                let isHotCenter = (luma > 0.78 && g >= r + 6.0 && b >= r + 6.0)
                if isSoftCyan || isHotCenter {
                    isEmitter[np] = true
                    queue.append(np)
                }
            }
        }
    }

    // Pass 3: Darken emitter pixels on base sprite into realistic smoked slate glass,
    // neutralize immediate 2px cyan bezel bounce, and emit crisp pure-white core mask.
    var base = fitted
    var coreMask = RGBAImage(width: w, height: h)

    for y in 0..<h {
        for x in 0..<w {
            let p = y * w + x
            let i = p * 4
            let a = Int(fitted.data[i + 3])
            if a == 0 { continue }
            let r = Double(fitted.data[i])
            let g = Double(fitted.data[i + 1])
            let b = Double(fitted.data[i + 2])
            let maxC = max(r, max(g, b))
            let minC = min(r, min(g, b))
            let sat = maxC > 1.0 ? (maxC - minC) / maxC : 0.0
            let luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0

            if isEmitter[p] {
                // Dark smoked unpowered slate glass preserving subtle convex highlight modulation
                let glassR = 24.0 + 34.0 * luma
                let glassG = 30.0 + 40.0 * luma
                let glassB = 36.0 + 46.0 * luma
                base.data[i]     = UInt8(max(0, min(255, Int(glassR.rounded()))))
                base.data[i + 1] = UInt8(max(0, min(255, Int(glassG.rounded()))))
                base.data[i + 2] = UInt8(max(0, min(255, Int(glassB.rounded()))))

                let intensity = min(1.0, max(0.35, 0.35 + 0.70 * luma + 0.20 * sat))
                let mA = UInt8(max(0, min(255, Int((Double(a) * intensity).rounded()))))
                coreMask.data[i]     = 255
                coreMask.data[i + 1] = 255
                coreMask.data[i + 2] = 255
                coreMask.data[i + 3] = mA
            } else if g > r + 10.0 && b > r + 10.0 && sat > 0.13 {
                // Check if within 3px of an emitter pixel -> strip faint cyan bezel reflection into neutral steel
                var nearEmit = false
                outerLoop: for dy in -3...3 {
                    let ny = y + dy
                    if ny < 0 || ny >= h { continue }
                    for dx in -3...3 {
                        let nx = x + dx
                        if nx < 0 || nx >= w { continue }
                        if isEmitter[ny * w + nx] { nearEmit = true; break outerLoop }
                    }
                }
                if nearEmit {
                    let sl = r * 0.68 + min(g, b) * 0.32
                    base.data[i]     = UInt8(max(0, min(255, Int((sl * 0.92).rounded()))))
                    base.data[i + 1] = UInt8(max(0, min(255, Int((sl * 0.99).rounded()))))
                    base.data[i + 2] = UInt8(max(0, min(255, Int((sl * 1.06).rounded()))))
                }
            }
        }
    }

    // Pass 4: Add soft 2px neutral-white radial bloom around extracted optics for crisp additive lighting
    var bloomMask = coreMask
    let radius = 2
    for y in 0..<h {
        for x in 0..<w {
            let di = bloomMask.idx(x, y)
            if coreMask.data[di + 3] >= 220 { continue }
            var sumA = 0.0, wSum = 0.0
            for dy in -radius...radius {
                let ny = y + dy
                if ny < 0 || ny >= h { continue }
                for dx in -radius...radius {
                    let nx = x + dx
                    if nx < 0 || nx >= w { continue }
                    let wt = 1.0 / (1.0 + Double(dx * dx + dy * dy))
                    sumA += Double(coreMask.data[coreMask.idx(nx, ny) + 3]) * wt
                    wSum += wt
                }
            }
            if sumA > 1.0 {
                let ba = min(175.0, (sumA / wSum) * 1.30)
                if ba > Double(bloomMask.data[di + 3]) {
                    bloomMask.data[di]     = 255
                    bloomMask.data[di + 1] = 255
                    bloomMask.data[di + 2] = 255
                    bloomMask.data[di + 3] = UInt8(min(255, Int(ba.rounded())))
                }
            }
        }
    }

    return (base, bloomMask)
}

func cropFraction(_ src: RGBAImage, yStart: Double, yEnd: Double) -> RGBAImage {
    let w = src.width, h = src.height
    var minY = h, maxY = -1, minX = w, maxX = -1
    for y in 0..<h {
        for x in 0..<w {
            if src.data[src.idx(x, y) + 3] > 20 {
                if y < minY { minY = y }
                if y > maxY { maxY = y }
                if x < minX { minX = x }
                if x > maxX { maxX = x }
            }
        }
    }
    if maxY < minY { return src }
    let spanY = Double(maxY - minY + 1)
    let y0 = max(0, minY + Int(spanY * yStart))
    let y1 = min(h - 1, minY + Int(spanY * yEnd))
    let ch = max(1, y1 - y0 + 1)
    let cw = max(1, maxX - minX + 1)
    var out = RGBAImage(width: cw, height: ch)
    for y in 0..<ch {
        let s = ((y0 + y) * w + minX) * 4
        let d = (y * cw) * 4
        out.data[d..<(d + cw * 4)] = src.data[s..<(s + cw * 4)]
    }
    return out
}

func blit(_ src: RGBAImage, into dst: inout RGBAImage, x dx: Int, y dy: Int) {
    for y in 0..<src.height {
        let ty = dy + y
        if ty < 0 || ty >= dst.height { continue }
        for x in 0..<src.width {
            let tx = dx + x
            if tx < 0 || tx >= dst.width { continue }
            let si = src.idx(x, y)
            let di = dst.idx(tx, ty)
            let sa = Int(src.data[si + 3])
            if sa == 0 { continue }
            if sa == 255 || dst.data[di + 3] == 0 {
                dst.data[di]     = src.data[si]
                dst.data[di + 1] = src.data[si + 1]
                dst.data[di + 2] = src.data[si + 2]
                dst.data[di + 3] = src.data[si + 3]
            } else {
                let da = Int(dst.data[di + 3])
                let outA = sa + da * (255 - sa) / 255
                if outA > 0 {
                    for c in 0..<3 {
                        let num = Int(src.data[si + c]) * sa + Int(dst.data[di + c]) * da * (255 - sa) / 255
                        dst.data[di + c] = UInt8(min(255, num / outA))
                    }
                    dst.data[di + 3] = UInt8(min(255, outA))
                }
            }
        }
    }
}

// MARK: - Pixel-Aligned State Derivation (Damaged 80%, Broken 0%, Emissive Glow, Icon Outline)

func hash2D(_ x: Int, _ y: Int, _ seed: UInt32) -> Double {
    let ux = UInt32(truncatingIfNeeded: x)
    let uy = UInt32(truncatingIfNeeded: y)
    var n = (ux &* 374761393 &+ uy &* 668265263) ^ seed
    n = (n ^ (n >> 13)) &* 1274126177
    n = n ^ (n >> 16)
    return Double(n & 0xFFFF) / 65535.0
}

func smoothNoise(_ x: Double, _ y: Double, _ seed: UInt32) -> Double {
    let xi = Int(floor(x)), yi = Int(floor(y))
    let xf = x - Double(xi), yf = y - Double(yi)
    let u = xf * xf * (3 - 2 * xf)
    let v = yf * yf * (3 - 2 * yf)
    let a = hash2D(xi, yi, seed)
    let b = hash2D(xi + 1, yi, seed)
    let c = hash2D(xi, yi + 1, seed)
    let d = hash2D(xi + 1, yi + 1, seed)
    return (a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v
}

func fbm(_ x: Double, _ y: Double, _ seed: UInt32) -> Double {
    0.55 * smoothNoise(x, y, seed) +
    0.30 * smoothNoise(x * 2.1, y * 2.1, seed &+ 17) +
    0.15 * smoothNoise(x * 4.3, y * 4.3, seed &+ 53)
}

func makeDamagedVariant(_ src: RGBAImage, severe: Bool, seed: UInt32 = 42) -> RGBAImage {
    let w = src.width, h = src.height
    var out = src

    // 1. Fast 2-pass Chamfer distance-from-alpha-edge + luminance buffer for crevice & bevel awareness
    let inf = 999.0
    var distEdge = [Double](repeating: inf, count: w * h)
    var lumBuf   = [Double](repeating: 0.0, count: w * h)
    for y in 0..<h {
        for x in 0..<w {
            let p = y * w + x
            let i = p * 4
            let a = out.data[i + 3]
            if a < 40 {
                distEdge[p] = 0.0
            } else {
                lumBuf[p] = (0.299 * Double(out.data[i]) + 0.587 * Double(out.data[i + 1]) + 0.114 * Double(out.data[i + 2])) / 255.0
                var d = inf
                if x > 0 { d = min(d, distEdge[p - 1] + 1.0) }
                if y > 0 { d = min(d, distEdge[p - w] + 1.0) }
                if x > 0 && y > 0 { d = min(d, distEdge[p - w - 1] + 1.414) }
                if x + 1 < w && y > 0 { d = min(d, distEdge[p - w + 1] + 1.414) }
                distEdge[p] = d
            }
        }
    }
    for y in stride(from: h - 1, through: 0, by: -1) {
        for x in stride(from: w - 1, through: 0, by: -1) {
            let p = y * w + x
            var d = distEdge[p]
            if x + 1 < w { d = min(d, distEdge[p + 1] + 1.0) }
            if y + 1 < h { d = min(d, distEdge[p + w] + 1.0) }
            if x + 1 < w && y + 1 < h { d = min(d, distEdge[p + w + 1] + 1.414) }
            if x > 0 && y + 1 < h { d = min(d, distEdge[p + w - 1] + 1.414) }
            distEdge[p] = d
        }
    }

    // 2. Barotrauma-native industrial wear: edge paint chipping, vertical rust/oil streaks,
    //    crevice grime, and localized burn/scorch marks (NO giant 90%-black airbrush blobs!)
    for y in 0..<h {
        for x in 0..<w {
            let p = y * w + x
            let i = p * 4
            let a = out.data[i + 3]
            if a < 10 { continue }
            var r = Double(out.data[i])
            var g = Double(out.data[i + 1])
            var b = Double(out.data[i + 2])
            let maxC = max(r, max(g, b))
            let minC = min(r, min(g, b))
            let sat = maxC > 1.0 ? (maxC - minC) / maxC : 0.0

            // Dim glowing energy cores heavily when damaged/broken
            if sat > 0.28 && maxC > 95.0 {
                let lum = 0.299 * r + 0.587 * g + 0.114 * b
                let dim = severe ? 0.24 : 0.52
                r = (r * 0.28 + lum * 0.72) * dim
                g = (g * 0.28 + lum * 0.72) * dim
                b = (b * 0.28 + lum * 0.72) * dim
            }

            // Local luminance gradient identifies panel seams & bevel edges
            let lx0 = lumBuf[y * w + max(0, x - 1)]
            let lx1 = lumBuf[y * w + min(w - 1, x + 1)]
            let ly0 = lumBuf[max(0, y - 1) * w + x]
            let ly1 = lumBuf[min(h - 1, y + 1) * w + x]
            let seamGrad = min(1.0, hypot(lx1 - lx0, ly1 - ly0) * 3.8)
            let nearOuterEdge = distEdge[p] > 1.2 && distEdge[p] < 6.0

            let sx = Double(x) / max(10.0, Double(w) * 0.12)
            let sy = Double(y) / max(10.0, Double(h) * 0.12)

            // Gravity-aligned rust & oil drip streaks concentrated around panel crevices
            let streakN = fbm(sx * 2.4, sy * 0.65, seed &+ 19)
            let grimeN  = fbm(sx * 1.45, sy * 1.45, seed &+ 53)
            let fineN   = smoothNoise(Double(x) * 0.22, Double(y) * 0.22, seed &+ 97)

            let rustBias = (seamGrad * 0.26) + (nearOuterEdge ? 0.12 : 0.0)
            let rustThresh = severe ? 0.50 : 0.60
            let rustField = streakN * 0.65 + grimeN * 0.35 + rustBias
            if rustField > rustThresh {
                let t = min(1.0, (rustField - rustThresh) / (severe ? 0.34 : 0.38))
                // Oxidized iron-brown patina + crevice darkening (preserves metallic detail!)
                let rustStr = t * (severe ? 0.58 : 0.40)
                let rustR = 72.0 + fineN * 26.0
                let rustG = 40.0 + fineN * 14.0
                let rustB = 24.0 + fineN * 8.0
                r = r * (1.0 - rustStr) + rustR * rustStr
                g = g * (1.0 - rustStr) + rustG * rustStr
                b = b * (1.0 - rustStr) + rustB * rustStr
            }

            // Localized electrical scorch/soot patches (capped <= 0.68 darkening so underlying panels stay legible)
            let scorchN = fbm(sx * 1.15 + 3.1, sy * 1.15 - 1.7, seed &+ 131)
            let scorchThresh = severe ? 0.58 : 0.72
            if scorchN > scorchThresh {
                let st = min(1.0, (scorchN - scorchThresh) / (severe ? 0.28 : 0.26))
                let dark = st * (severe ? 0.66 : 0.42)
                r *= (1.0 - dark)
                g *= (1.0 - dark * 1.03)
                b *= (1.0 - dark * 1.06)
            }

            // Directional edge chipping & bare-steel micro-scratches along panel rims
            if (nearOuterEdge || seamGrad > 0.32) && fineN > (severe ? 0.68 : 0.78) {
                let chip = (fineN - (severe ? 0.68 : 0.78)) / (severe ? 0.32 : 0.22)
                if hash2D(x >> 1, y >> 1, seed &+ 211) > 0.45 {
                    // Bare scratched titanium glint
                    r = min(165.0, r + chip * 26.0)
                    g = min(170.0, g + chip * 28.0)
                    b = min(176.0, b + chip * 30.0)
                } else {
                    // Dark chipped paint notch
                    r *= (1.0 - chip * 0.42)
                    g *= (1.0 - chip * 0.42)
                    b *= (1.0 - chip * 0.42)
                }
            }

            // Subtle overall weathered darkening
            let baseDim = severe ? 0.80 : 0.90
            out.data[i]     = UInt8(max(0, min(255, Int((r * baseDim).rounded()))))
            out.data[i + 1] = UInt8(max(0, min(255, Int((g * baseDim).rounded()))))
            out.data[i + 2] = UInt8(max(0, min(255, Int((b * baseDim).rounded()))))
        }
    }

    // 3. Compact, jagged branched armor/glass micro-fractures strictly inside solid interior (distEdge >= 5px)
    //    drawn with dark crevice core + subtle 1px metallic catchlight highlight edge
    let crackOverlay = renderTopLeft(width: w, height: h) { ctx in
        ctx.setLineCap(.round)
        ctx.setLineJoin(.round)
        let numCracks = severe ? 5 : 2
        let minDim = CGFloat(min(w, h))
        for k in 0..<numCracks {
            let sx = CGFloat(w) * CGFloat(0.26 + 0.48 * hash2D(k, 1, seed))
            let sy = CGFloat(h) * CGFloat(0.24 + 0.52 * hash2D(k, 2, seed))
            var ang = CGFloat(hash2D(k, 9, seed) * Double.pi * 2.0)
            var cx = sx, cy = sy
            let segs = severe ? 4 : 3
            for s in 0..<segs {
                let jitter = CGFloat((hash2D(k * 17 + s, 7, seed) - 0.5) * 1.15)
                ang += jitter
                let len = minDim * CGFloat(severe ? 0.055 : 0.042) * CGFloat(1.0 - Double(s) * 0.14)
                let nx = cx + cos(ang) * len
                let ny = cy + sin(ang) * len
                let lw = max(0.75, CGFloat(severe ? 1.65 : 1.15) * CGFloat(1.0 - Double(s) * 0.18))

                // Subtle 1px offset pale titanium highlight bevel (encoded in G/B > R = catchlight flag? No, draw dark crack alpha directly)
                ctx.setStrokeColor(cgColor(0.06, 0.07, 0.09, severe ? 0.84 : 0.62))
                ctx.setLineWidth(lw)
                ctx.beginPath()
                ctx.move(to: CGPoint(x: cx, y: cy))
                ctx.addLine(to: CGPoint(x: nx, y: ny))
                ctx.strokePath()

                // Short hairline branch on severe damage
                if severe && s == 1 {
                    let bAng = ang + CGFloat(hash2D(k, 31, seed) > 0.5 ? 0.72 : -0.72)
                    let bx = nx + cos(bAng) * (len * 0.55)
                    let by = ny + sin(bAng) * (len * 0.55)
                    ctx.setLineWidth(max(0.65, lw * 0.65))
                    ctx.beginPath()
                    ctx.move(to: CGPoint(x: nx, y: ny))
                    ctx.addLine(to: CGPoint(x: bx, y: by))
                    ctx.strokePath()
                }
                cx = nx; cy = ny
            }
        }
    }
    for y in 1..<(h - 1) {
        for x in 1..<(w - 1) {
            let p = y * w + x
            if distEdge[p] < 4.5 { continue }
            let i = p * 4
            let sa = Int(out.data[i + 3])
            let ca = Int(crackOverlay.data[i + 3])
            if sa > 80 && ca > 24 {
                let f = Double(ca) / 255.0
                out.data[i]     = UInt8(max(10, Int((Double(out.data[i])     * (1.0 - f * 0.78)).rounded())))
                out.data[i + 1] = UInt8(max(12, Int((Double(out.data[i + 1]) * (1.0 - f * 0.78)).rounded())))
                out.data[i + 2] = UInt8(max(14, Int((Double(out.data[i + 2]) * (1.0 - f * 0.78)).rounded())))
                // Subtle metallic catchlight bevel on pixel immediately top-left of gouge
                let pHi = (y - 1) * w + (x - 1)
                if distEdge[pHi] >= 5.0 && crackOverlay.data[pHi * 4 + 3] < 16 {
                    let hi = pHi * 4
                    let boost = f * 18.0
                    out.data[hi]     = UInt8(min(175, Int((Double(out.data[hi])     + boost).rounded())))
                    out.data[hi + 1] = UInt8(min(178, Int((Double(out.data[hi + 1]) + boost).rounded())))
                    out.data[hi + 2] = UInt8(min(182, Int((Double(out.data[hi + 2]) + boost).rounded())))
                }
            }
        }
    }
    return out
}

func makeEmissiveGlow(_ src: RGBAImage, accentHex: UInt32) -> RGBAImage {
    let w = src.width, h = src.height
    let ar = Double((accentHex >> 16) & 0xFF)
    let ag = Double((accentHex >> 8) & 0xFF)
    let ab = Double(accentHex & 0xFF)

    // Hue-family gate: violet devices never falsely extract cool titanium-slate steel highlights,
    // and cyan/emerald devices never falsely extract decorative Descendants plum trim.
    let wantsViolet    = (ar > ag + 14.0 && ab > ag + 14.0)
    let wantsCyanGreen = !wantsViolet && (ag > ar + 14.0 || ab > ar + 14.0)

    var mask = RGBAImage(width: w, height: h)
    var foundAny = false
    for p in 0..<(w * h) {
        let i = p * 4
        let a = Int(src.data[i + 3])
        if a < 30 { continue }
        let r = Double(src.data[i]), g = Double(src.data[i + 1]), b = Double(src.data[i + 2])
        let maxC = max(r, max(g, b))
        let minC = min(r, min(g, b))
        let sat = maxC > 1 ? (maxC - minC) / maxC : 0
        let distAccent = sqrt((r - ar) * (r - ar) + (g - ag) * (g - ag) + (b - ab) * (b - ab))

        let matched: Bool
        if wantsViolet {
            let isPlumViolet   = (sat > 0.18 && maxC > 72.0 && r > g + 12.0 && b > g + 12.0)
            let isIndigoTube   = (sat > 0.30 && maxC > 78.0 && b > g + 22.0 && b > r + 6.0)
            let isAccentMatch  = (sat > 0.18 && distAccent < 82.0 && maxC > 82.0 && r > g + 8.0 && b > g + 8.0)
            matched = isPlumViolet || isIndigoTube || isAccentMatch
        } else if wantsCyanGreen {
            let isCyanOrGreenGlow = (sat > 0.28 && maxC > 68.0 && g > r + 16.0 && (b - g) < 16.0)
            let isAccentMatch = (sat > 0.24 && distAccent < 88.0 && maxC > 88.0 && g > r + 14.0)
            matched = isCyanOrGreenGlow || isAccentMatch
        } else {
            matched = (sat > 0.28 && distAccent < 95.0 && maxC > 110.0)
        }

        if matched {
            foundAny = true
            let strength = min(1.0, max(0.42, (sat - 0.12) * 1.75))
            mask.data[i]     = UInt8(min(255, Int((r * 0.45 + ar * 0.55 + 24.0).rounded())))
            mask.data[i + 1] = UInt8(min(255, Int((g * 0.45 + ag * 0.55 + 24.0).rounded())))
            mask.data[i + 2] = UInt8(min(255, Int((b * 0.45 + ab * 0.55 + 24.0).rounded())))
            mask.data[i + 3] = UInt8(min(255, Int((strength * Double(a)).rounded())))
        }
    }

    // Fallback subtle central energy halo if source sprite had very muted saturation
    if !foundAny {
        return renderTopLeft(width: w, height: h) { ctx in
            let cx = CGFloat(w) * 0.5, cy = CGFloat(h) * 0.5
            let rad = CGFloat(min(w, h)) * 0.30
            let grad = CGGradient(
                colorsSpace: CGColorSpaceCreateDeviceRGB(),
                colors: [hexColor(accentHex, 0.80), hexColor(accentHex, 0.0)] as CFArray,
                locations: [0.0, 1.0]
            )!
            ctx.drawRadialGradient(grad, startCenter: CGPoint(x: cx, y: cy), startRadius: 1, endCenter: CGPoint(x: cx, y: cy), endRadius: rad, options: [])
        }
    }

    // Add soft 3px bloom around extracted emissive core
    var bloom = mask
    let radius = 3
    for y in 0..<h {
        for x in 0..<w {
            let di = bloom.idx(x, y)
            if mask.data[di + 3] > 200 { continue }
            var sumA = 0.0, sumR = 0.0, sumG = 0.0, sumB = 0.0, wSum = 0.0
            for dy in -radius...radius {
                let ny = y + dy
                if ny < 0 || ny >= h { continue }
                for dx in -radius...radius {
                    let nx = x + dx
                    if nx < 0 || nx >= w { continue }
                    let wt = 1.0 / (1.0 + Double(dx * dx + dy * dy))
                    let si = mask.idx(nx, ny)
                    let sa = Double(mask.data[si + 3])
                    sumA += sa * wt
                    sumR += Double(mask.data[si]) * sa * wt
                    sumG += Double(mask.data[si + 1]) * sa * wt
                    sumB += Double(mask.data[si + 2]) * sa * wt
                    wSum += wt
                }
            }
            if sumA > 1.0 {
                let ba = min(195.0, (sumA / wSum) * 1.45)
                if ba > Double(bloom.data[di + 3]) {
                    bloom.data[di]     = UInt8(min(255, Int((sumR / sumA).rounded())))
                    bloom.data[di + 1] = UInt8(min(255, Int((sumG / sumA).rounded())))
                    bloom.data[di + 2] = UInt8(min(255, Int((sumB / sumA).rounded())))
                    bloom.data[di + 3] = UInt8(min(255, Int(ba.rounded())))
                }
            }
        }
    }
    return bloom
}

enum IconCardStyle {
    case none
    case catalogSlate     // Home & Harbor Descendants dark armored data-slate (ItemCatalogBlueprint)
    case recipeBlueprint  // Barotrauma folded cobalt-indigo technical blueprint sheet (fabrication unlock)
}

func makeInventoryIcon(
    _ src: RGBAImage,
    accentHex: UInt32,
    cardStyle: IconCardStyle = .none,
    rotateDegrees: CGFloat = 0.0
) -> RGBAImage {
    let prepared = abs(rotateDegrees) > 0.01 ? rotateImage(src, degrees: rotateDegrees) : src

    switch cardStyle {
    case .catalogSlate:
        // Home & Harbor Descendants dark armored catalog data-slate (chamfered corners, brushed pewter rim,
        // plum/accent top header bar, subtle scanlines, pale-silver/cyan X-ray silhouette)
        let mini = trimAndFit(prepared, targetW: 40, targetH: 36, pad: 1)
        return renderTopLeft(width: 64, height: 64) { ctx in
            let p = CGMutablePath()
            let x0: CGFloat = 4, y0: CGFloat = 7, x1: CGFloat = 60, y1: CGFloat = 57, ch: CGFloat = 6
            p.move(to: CGPoint(x: x0 + ch, y: y0))
            p.addLine(to: CGPoint(x: x1 - ch, y: y0))
            p.addLine(to: CGPoint(x: x1, y: y0 + ch))
            p.addLine(to: CGPoint(x: x1, y: y1 - ch))
            p.addLine(to: CGPoint(x: x1 - ch, y: y1))
            p.addLine(to: CGPoint(x: x0 + ch, y: y1))
            p.addLine(to: CGPoint(x: x0, y: y1 - ch))
            p.addLine(to: CGPoint(x: x0, y: y0 + ch))
            p.closeSubpath()

            // Dark charcoal casing shadow + recessed slate body
            ctx.saveGState()
            ctx.addPath(p); ctx.clip()
            let bgGrad = CGGradient(
                colorsSpace: CGColorSpaceCreateDeviceRGB(),
                colors: [hexColor(0x1D252E, 0.98), hexColor(0x10161D, 0.98)] as CFArray,
                locations: [0.0, 1.0]
            )!
            ctx.drawLinearGradient(bgGrad, start: CGPoint(x: 0, y: y0), end: CGPoint(x: 0, y: y1), options: [])

            // Top Descendants plum/accent catalog header strip
            ctx.setFillColor(hexColor(Palette.catalogPlum, 0.72))
            ctx.fill(CGRect(x: x0, y: y0, width: x1 - x0, height: 8))
            ctx.setFillColor(hexColor(accentHex, 0.85))
            ctx.fill(CGRect(x: x0 + 9, y: y0 + 2.5, width: 20, height: 3))
            ctx.setFillColor(hexColor(0xD8E4EC, 0.90))
            ctx.fill(CGRect(x: x1 - 15, y: y0 + 2.5, width: 6, height: 3))

            // Subtle dark holographic scanlines
            ctx.setFillColor(cgColor(0, 0, 0, 0.16))
            for sy in stride(from: Int(y0) + 9, to: Int(y1), by: 3) {
                ctx.fill(CGRect(x: x0, y: CGFloat(sy), width: x1 - x0, height: 1))
            }

            // Crisp pale holographic silver-accent elevation silhouette
            let ar = Double((accentHex >> 16) & 0xFF)
            let ag = Double((accentHex >> 8) & 0xFF)
            let ab = Double(accentHex & 0xFF)
            var tinted = mini
            for k in 0..<(mini.width * mini.height) {
                let idx = k * 4
                if tinted.data[idx + 3] > 20 {
                    let lum = (0.299 * Double(tinted.data[idx]) + 0.587 * Double(tinted.data[idx + 1]) + 0.114 * Double(tinted.data[idx + 2])) / 255.0
                    let v = min(1.0, 0.42 + lum * 0.92)
                    tinted.data[idx]     = UInt8(min(255, Int((ar * 0.55 + 215.0 * 0.45) * v)))
                    tinted.data[idx + 1] = UInt8(min(255, Int((ag * 0.55 + 225.0 * 0.45) * v)))
                    tinted.data[idx + 2] = UInt8(min(255, Int((ab * 0.55 + 235.0 * 0.45) * v)))
                }
            }
            if let cg = tinted.toCGImage() {
                ctx.saveGState()
                ctx.translateBy(x: 12, y: 53)
                ctx.scaleBy(x: 1, y: -1)
                ctx.draw(cg, in: CGRect(x: 0, y: 0, width: 40, height: 36))
                ctx.restoreGState()
            }
            ctx.restoreGState()

            // Brushed pewter outer frame + dark outer edge
            ctx.addPath(p); ctx.setStrokeColor(hexColor(0x0B0E13, 0.95)); ctx.setLineWidth(2.6); ctx.strokePath()
            ctx.addPath(p); ctx.setStrokeColor(hexColor(0x6C7A88, 0.90)); ctx.setLineWidth(1.3); ctx.strokePath()
        }

    case .recipeBlueprint:
        // Barotrauma folded cobalt-indigo technical blueprint sheet (dog-eared corner fold,
        // fine drafting grid, weathered paper crease, warm ochre fabrication seal tab, bright white-cyan schematic)
        let mini = trimAndFit(prepared, targetW: 44, targetH: 44, pad: 1)
        return renderTopLeft(width: 64, height: 64) { ctx in
            let x0: CGFloat = 6, y0: CGFloat = 5, x1: CGFloat = 58, y1: CGFloat = 59, fold: CGFloat = 12
            let sheet = CGMutablePath()
            sheet.move(to: CGPoint(x: x0, y: y0))
            sheet.addLine(to: CGPoint(x: x1 - fold, y: y0))
            sheet.addLine(to: CGPoint(x: x1, y: y0 + fold))
            sheet.addLine(to: CGPoint(x: x1, y: y1))
            sheet.addLine(to: CGPoint(x: x0, y: y1))
            sheet.closeSubpath()

            ctx.saveGState()
            ctx.addPath(sheet); ctx.clip()

            // Deep weathered Barotrauma cobalt-indigo blueprint paper
            let paperGrad = CGGradient(
                colorsSpace: CGColorSpaceCreateDeviceRGB(),
                colors: [hexColor(0x1E3D5E, 0.98), hexColor(0x12263D, 0.98)] as CFArray,
                locations: [0.0, 1.0]
            )!
            ctx.drawLinearGradient(paperGrad, start: CGPoint(x: x0, y: y0), end: CGPoint(x: x1, y: y1), options: [])

            // Subtle vertical paper fold crease slightly left of center
            ctx.setFillColor(cgColor(0, 0, 0, 0.14))
            ctx.fill(CGRect(x: 29, y: y0, width: 2.5, height: y1 - y0))
            ctx.setFillColor(cgColor(1, 1, 1, 0.06))
            ctx.fill(CGRect(x: 31.5, y: y0, width: 1.5, height: y1 - y0))

            // Fine architectural drafting grid
            ctx.setStrokeColor(hexColor(0xA6D4EE, 0.15))
            ctx.setLineWidth(0.7)
            for gx in stride(from: x0 + 6, through: x1 - 4, by: 7.0) {
                ctx.move(to: CGPoint(x: gx, y: y0)); ctx.addLine(to: CGPoint(x: gx, y: y1))
            }
            for gy in stride(from: y0 + 6, through: y1 - 4, by: 7.0) {
                ctx.move(to: CGPoint(x: x0, y: gy)); ctx.addLine(to: CGPoint(x: x1, y: gy))
            }
            ctx.strokePath()

            // Crisp bright drafting-white/ice-blue blueprint silhouette with edge emphasis
            var draft = mini
            for y in 0..<mini.height {
                for x in 0..<mini.width {
                    let idx = draft.idx(x, y)
                    let a = Int(draft.data[idx + 3])
                    if a <= 20 { continue }
                    var isEdge = false
                    for (dx, dy) in [(-1, 0), (1, 0), (0, -1), (0, 1)] {
                        let nx = x + dx, ny = y + dy
                        if nx < 0 || nx >= mini.width || ny < 0 || ny >= mini.height || mini.data[mini.idx(nx, ny) + 3] < 40 {
                            isEdge = true; break
                        }
                    }
                    let lum = (0.299 * Double(draft.data[idx]) + 0.587 * Double(draft.data[idx + 1]) + 0.114 * Double(draft.data[idx + 2])) / 255.0
                    let v = isEdge ? 1.0 : min(0.95, 0.45 + lum * 0.78)
                    draft.data[idx]     = UInt8(min(255, Int(214.0 * v)))
                    draft.data[idx + 1] = UInt8(min(255, Int(238.0 * v)))
                    draft.data[idx + 2] = UInt8(min(255, Int(252.0 * v)))
                }
            }
            if let cg = draft.toCGImage() {
                ctx.saveGState()
                ctx.translateBy(x: 9, y: 55)
                ctx.scaleBy(x: 1, y: -1)
                ctx.draw(cg, in: CGRect(x: 0, y: 0, width: 44, height: 44))
                ctx.restoreGState()
            }

            // Bottom-left warm ochre fabrication seal tab (clearly distinguishes unlockable recipes)
            ctx.setFillColor(hexColor(accentHex, 0.90))
            ctx.fill(CGRect(x: x0 + 3, y: y1 - 6.5, width: 16, height: 3.5))
            ctx.restoreGState()

            // Dog-ear folded top-right flap
            let flap = CGMutablePath()
            flap.move(to: CGPoint(x: x1 - fold, y: y0))
            flap.addLine(to: CGPoint(x: x1 - fold, y: y0 + fold))
            flap.addLine(to: CGPoint(x: x1, y: y0 + fold))
            flap.closeSubpath()
            ctx.addPath(flap); ctx.setFillColor(hexColor(0x5B86AD, 0.92)); ctx.fillPath()
            ctx.addPath(flap); ctx.setStrokeColor(hexColor(0x0E1D30, 0.90)); ctx.setLineWidth(1.0); ctx.strokePath()

            // Crisp blueprint sheet outer contour
            ctx.addPath(sheet); ctx.setStrokeColor(hexColor(0x0B1522, 0.95)); ctx.setLineWidth(2.0); ctx.strokePath()
            ctx.addPath(sheet); ctx.setStrokeColor(hexColor(0x7DA8CC, 0.75)); ctx.setLineWidth(1.0); ctx.strokePath()
        }

    case .none:
        // Borderless Descendants hardware icon — NO extra thick black comic outline!
        return trimAndFit(prepared, targetW: 64, targetH: 64, pad: 3)
    }
}

func makeDivingSuitBustIcon(
    _ src: RGBAImage,
    size: Int,
    bustEndFrac: Double,
    padTop: Int,
    padBottom: Int,
    padSide: Int
) -> RGBAImage {
    // Vanilla-authentic diving suit <InventoryIcon> bust (matches InventoryIconAtlas2.png 128x128 suits):
    // head + broad shoulders + upper chest filling the slot cleanly, transparent backdrop,
    // flat opaque horizontal bottom cut above waist/belt (zero hands/legs/boots).
    let w = src.width, h = src.height
    var minX = w, minY = h, maxX = -1, maxY = -1
    for y in 0..<h {
        for x in 0..<w {
            if src.data[src.idx(x, y) + 3] > 20 {
                if x < minX { minX = x }
                if x > maxX { maxX = x }
                if y < minY { minY = y }
                if y > maxY { maxY = y }
            }
        }
    }
    if maxX < minX || maxY < minY {
        return RGBAImage(width: size, height: size)
    }

    let fullH = maxY - minY + 1
    let cropH = max(1, Int((Double(fullH) * bustEndFrac).rounded()))
    let yEnd = min(maxY, minY + cropH - 1)
    let actualH = yEnd - minY + 1

    // Find tight horizontal bounds of the bust region so helmet & shoulders center cleanly
    var bMinX = w, bMaxX = -1
    for y in minY...yEnd {
        for x in minX...maxX {
            if src.data[src.idx(x, y) + 3] > 20 {
                if x < bMinX { bMinX = x }
                if x > bMaxX { bMaxX = x }
            }
        }
    }
    if bMaxX < bMinX {
        return RGBAImage(width: size, height: size)
    }

    let cropW = bMaxX - bMinX + 1
    var cropped = RGBAImage(width: cropW, height: actualH)
    for y in 0..<actualH {
        let sOff = ((minY + y) * w + bMinX) * 4
        let dOff = (y * cropW) * 4
        cropped.data[dOff..<(dOff + cropW * 4)] = src.data[sOff..<(sOff + cropW * 4)]
    }
    guard let cg = cropped.toCGImage() else { return RGBAImage(width: size, height: size) }

    let availW = CGFloat(max(1, size - padSide * 2))
    let availH = CGFloat(max(1, size - padTop - padBottom))
    let scale = availH / CGFloat(actualH)
    let drawW = CGFloat(cropW) * scale
    let drawH = availH
    let drawX = (CGFloat(size) - drawW) * 0.5
    let drawY = CGFloat(padTop)

    return renderTopLeft(width: size, height: size) { ctx in
        ctx.saveGState()
        ctx.clip(to: CGRect(x: CGFloat(padSide), y: CGFloat(padTop), width: availW, height: availH))
        ctx.translateBy(x: 0, y: drawY * 2 + drawH)
        ctx.scaleBy(x: 1, y: -1)
        ctx.draw(cg, in: CGRect(x: drawX, y: drawY, width: drawW, height: drawH))
        ctx.restoreGState()
    }
}

// MARK: - Dark Inverted X-Ray Schematic Card Renderer (Matches DLC DescendantsWeaponUI.png: 256x389)

func makeSchematicCard(from src: RGBAImage, isDirectional: Bool = true, seed: UInt32 = 808) -> RGBAImage {
    let w = 256, h = 389
    let fitted = trimAndFit(src, targetW: 214, targetH: 316, pad: 8)
    let fw = fitted.width, fh = fitted.height

    var lum = [Double](repeating: 0.0, count: fw * fh)
    var alp = [Double](repeating: 0.0, count: fw * fh)
    for y in 0..<fh {
        for x in 0..<fw {
            let o = fitted.idx(x, y)
            let p = y * fw + x
            alp[p] = Double(fitted.data[o + 3]) / 255.0
            lum[p] = (0.2126 * Double(fitted.data[o]) + 0.7152 * Double(fitted.data[o + 1]) + 0.0722 * Double(fitted.data[o + 2])) / 255.0
        }
    }

    // 1. Two-pass Chamfer distance-to-exterior for luminous pale X-ray outer shell contour
    let inf = 9999.0
    var dist = [Double](repeating: inf, count: fw * fh)
    for y in 0..<fh {
        for x in 0..<fw {
            let p = y * fw + x
            if alp[p] < 0.35 {
                dist[p] = 0.0
            } else {
                var d = inf
                if x > 0 { d = min(d, dist[p - 1] + 1.0) }
                if y > 0 { d = min(d, dist[p - fw] + 1.0) }
                if x > 0 && y > 0 { d = min(d, dist[p - fw - 1] + 1.414) }
                if x + 1 < fw && y > 0 { d = min(d, dist[p - fw + 1] + 1.414) }
                dist[p] = d
            }
        }
    }
    for y in stride(from: fh - 1, through: 0, by: -1) {
        for x in stride(from: fw - 1, through: 0, by: -1) {
            let p = y * fw + x
            var d = dist[p]
            if x + 1 < fw { d = min(d, dist[p + 1] + 1.0) }
            if y + 1 < fh { d = min(d, dist[p + fw] + 1.0) }
            if x + 1 < fw && y + 1 < fh { d = min(d, dist[p + fw + 1] + 1.414) }
            if x > 0 && y + 1 < fh { d = min(d, dist[p + fw - 1] + 1.414) }
            dist[p] = d
        }
    }

    // 2. Local box mean (radius 4) for crisp high-pass internal mechanical ribs & bolts
    var blur = [Double](repeating: 0.0, count: fw * fh)
    var tmp  = [Double](repeating: 0.0, count: fw * fh)
    let rad = 4
    for y in 0..<fh {
        var s = 0.0, c = 0.0
        for x in 0..<min(fw, rad + 1) { s += lum[y * fw + x]; c += 1.0 }
        for x in 0..<fw {
            tmp[y * fw + x] = s / c
            if x + rad + 1 < fw { s += lum[y * fw + x + rad + 1]; c += 1.0 }
            if x - rad >= 0     { s -= lum[y * fw + x - rad];     c -= 1.0 }
        }
    }
    for x in 0..<fw {
        var s = 0.0, c = 0.0
        for y in 0..<min(fh, rad + 1) { s += tmp[y * fw + x]; c += 1.0 }
        for y in 0..<fh {
            blur[y * fw + x] = s / c
            if y + rad + 1 < fh { s += tmp[(y + rad + 1) * fw + x]; c += 1.0 }
            if y - rad >= 0     { s -= tmp[(y - rad) * fw + x];     c -= 1.0 }
        }
    }

    var out = RGBAImage(width: w, height: h)
    let ox = (w - fw) / 2
    let oy = (h - fh) / 2

    // 3. Inverted dark charcoal X-ray radiograph matching DescendantsWeaponUI.png
    for y in 1..<(fh - 1) {
        let scanline = (y % 3 == 0) ? 0.84 : 1.05
        for x in 1..<(fw - 1) {
            let p = y * fw + x
            let a = alp[p]
            if a < 0.05 { continue }

            let gx = -lum[p - fw - 1] + lum[p - fw + 1]
                   - 2.0 * lum[p - 1] + 2.0 * lum[p + 1]
                   - lum[p + fw - 1] + lum[p + fw + 1]
            let gy = -lum[p - fw - 1] - 2.0 * lum[p - fw] - lum[p - fw + 1]
                   + lum[p + fw - 1] + 2.0 * lum[p + fw] + lum[p + fw + 1]
            let edge = min(1.0, sqrt(gx * gx + gy * gy) * 1.35)
            let hp   = min(1.0, abs(lum[p] - blur[p]) * 1.85)

            // Deep smoky charcoal interior body + luminous pale mechanical edges & silhouette rim
            let darkBody = 0.06 + pow(lum[p], 1.15) * 0.22
            let d = dist[p]
            let rimGlow = exp(-d / 2.2) * 0.56 + exp(-d / 0.85) * 0.30
            let grain = (hash2D(x, y, seed) - 0.5) * 0.035

            let v = max(0.04, min(0.96, (darkBody + edge * 0.46 + hp * 0.26 + rimGlow) * scanline + grain))
            let byte = UInt8(max(0, min(255, Int((v * 255.0).rounded()))))

            let di = out.idx(ox + x, oy + y)
            out.data[di]     = byte
            out.data[di + 1] = byte
            out.data[di + 2] = byte
            out.data[di + 3] = UInt8(max(0, min(255, Int((a * 255.0).rounded()))))
        }
    }

    // 4. Crisp subtle radiographic registration ticks + dashed containment field arc
    let overlay = renderTopLeft(width: w, height: h) { ctx in
        ctx.setStrokeColor(cgColor(0.88, 0.90, 0.92, 0.36))
        ctx.setLineWidth(1.4)
        let pts: [(CGFloat, CGFloat, CGFloat, CGFloat)] = [
            (16, 20, 14, 14), (240, 20, -14, 14), (16, 369, 14, -14), (240, 369, -14, -14)
        ]
        for (px, py, dx, dy) in pts {
            ctx.move(to: CGPoint(x: px + dx, y: py)); ctx.addLine(to: CGPoint(x: px, y: py)); ctx.addLine(to: CGPoint(x: px, y: py + dy))
        }
        ctx.strokePath()

        ctx.setLineDash(phase: 0, lengths: [7, 5])
        ctx.setStrokeColor(cgColor(0.90, 0.92, 0.94, 0.44))
        ctx.setLineWidth(1.8)
        if isDirectional {
            ctx.addArc(center: CGPoint(x: 128, y: 170), radius: 108, startAngle: CGFloat.pi * 1.18, endAngle: CGFloat.pi * 1.82, clockwise: false)
            ctx.strokePath()
        } else {
            ctx.addArc(center: CGPoint(x: 128, y: 194), radius: 112, startAngle: -CGFloat.pi * 0.24, endAngle: CGFloat.pi * 0.24, clockwise: false)
            ctx.strokePath()
            ctx.addArc(center: CGPoint(x: 128, y: 194), radius: 112, startAngle: CGFloat.pi * 0.76, endAngle: CGFloat.pi * 1.24, clockwise: false)
            ctx.strokePath()
        }
    }
    blit(overlay, into: &out, x: 0, y: 0)
    return out
}

// MARK: - Track B Procedural Vector Atlases (hex_grid.png, AegisUIAtlas.png)

func generateHexGrid() -> RGBAImage {
    // 256x256 mathematically seamless tileable honeycomb lattice (white on transparent)
    // Choose periodic grid: cols = 8 (dx = 32), rows = 8 (dy = 32)
    // A stretched regular-ish hex fits seamlessly in W=256, H=256 when:
    // Horizontal column spacing = 32 (8 cols -> 256), vertical row spacing = 32 (8 rows -> 256), odd cols shifted +16y!
    let w = 256, h = 256
    let dx: CGFloat = 32.0
    let dy: CGFloat = 32.0
    let rx: CGFloat = 21.3333 // flat-top hex half-width (dx = 1.5 * rx -> rx = 32/1.5 = 21.3333)
    let ry: CGFloat = 16.0    // hex half-height (dy = 2 * ry -> ry = 16)

    func hexPath(cx: CGFloat, cy: CGFloat) -> CGPath {
        let p = CGMutablePath()
        p.move(to: CGPoint(x: cx + rx, y: cy))
        p.addLine(to: CGPoint(x: cx + rx * 0.5, y: cy + ry))
        p.addLine(to: CGPoint(x: cx - rx * 0.5, y: cy + ry))
        p.addLine(to: CGPoint(x: cx - rx, y: cy))
        p.addLine(to: CGPoint(x: cx - rx * 0.5, y: cy - ry))
        p.addLine(to: CGPoint(x: cx + rx * 0.5, y: cy - ry))
        p.closeSubpath()
        return p
    }

    return renderTopLeft(width: w, height: h) { ctx in
        // Layer 1: Faint inner hex cell fill gradient for holographic depth
        for col in -1...9 {
            for row in -1...9 {
                let cx = CGFloat(col) * dx
                let cy = CGFloat(row) * dy + ((col & 1) != 0 ? dy * 0.5 : 0)
                let p = hexPath(cx: cx, cy: cy)
                ctx.saveGState()
                ctx.addPath(p)
                ctx.clip()
                let cellAlpha: CGFloat = ((col + row * 3) & 3) == 0 ? 0.11 : 0.06
                let grad = CGGradient(
                    colorsSpace: CGColorSpaceCreateDeviceRGB(),
                    colors: [cgColor(1, 1, 1, 0.02), cgColor(1, 1, 1, cellAlpha)] as CFArray,
                    locations: [0.0, 1.0]
                )!
                ctx.drawRadialGradient(grad, startCenter: CGPoint(x: cx, y: cy), startRadius: 0, endCenter: CGPoint(x: cx, y: cy), endRadius: rx, options: [])
                ctx.restoreGState()
            }
        }
        // Layer 2: Soft outer bloom along hex edges
        ctx.setLineJoin(.miter)
        ctx.setStrokeColor(cgColor(1, 1, 1, 0.24))
        ctx.setLineWidth(5.0)
        for col in -1...9 {
            for row in -1...9 {
                let cx = CGFloat(col) * dx
                let cy = CGFloat(row) * dy + ((col & 1) != 0 ? dy * 0.5 : 0)
                ctx.addPath(hexPath(cx: cx, cy: cy))
            }
        }
        ctx.strokePath()

        // Layer 3: Crisp luminous hex wire lattice
        ctx.setStrokeColor(cgColor(1, 1, 1, 0.92))
        ctx.setLineWidth(1.75)
        for col in -1...9 {
            for row in -1...9 {
                let cx = CGFloat(col) * dx
                let cy = CGFloat(row) * dy + ((col & 1) != 0 ? dy * 0.5 : 0)
                ctx.addPath(hexPath(cx: cx, cy: cy))
            }
        }
        ctx.strokePath()

        // Layer 4: Subtle bright nodes at vertices
        ctx.setFillColor(cgColor(1, 1, 1, 0.95))
        for col in -1...9 {
            for row in -1...9 {
                let cx = CGFloat(col) * dx
                let cy = CGFloat(row) * dy + ((col & 1) != 0 ? dy * 0.5 : 0)
                for (vx, vy) in [(cx + rx, cy), (cx + rx * 0.5, cy + ry), (cx - rx * 0.5, cy + ry)] {
                    ctx.fillEllipse(in: CGRect(x: vx - 1.5, y: vy - 1.5, width: 3.0, height: 3.0))
                }
            }
        }
    }
}

func generateHardlightField() -> RGBAImage {
    // 256x256 100% seamlessly tileable (periodic in X & Y for LinearWrap UV scrolling)
    // painterly Barotrauma-native hardlight plasma texture (white-on-transparent for runtime tinting):
    //   - Domain-warped multi-octave periodic marbled plasma clouds (LaserLargeGreen.png aesthetic)
    //   - Organic ridged plasma filaments & subtle weathered scan-striations (DescendantsDecorativeItems.png)
    //   - Faint, plasma-refracted, noise-eroded 6x6 hex micro-etching (subtle Aegis architectural hint)
    //   - Fine industrial grain; natural tonal range alpha ~25..215, mean ~75..100 for lush additive depth
    let w = 256, h = 256
    var out = RGBAImage(width: w, height: h)

    @inline(__always)
    func periodicSmoothNoise(_ u: Double, _ v: Double, periodX: Int, periodY: Int, seed: UInt32) -> Double {
        let fx = u * Double(periodX)
        let fy = v * Double(periodY)
        let xi = Int(floor(fx))
        let yi = Int(floor(fy))
        let xf = fx - Double(xi)
        let yf = fy - Double(yi)
        // Quintic C2 smoothstep eliminates bilinear axis creases
        let su = xf * xf * xf * (xf * (xf * 6.0 - 15.0) + 10.0)
        let sv = yf * yf * yf * (yf * (yf * 6.0 - 15.0) + 10.0)
        let x0 = ((xi % periodX) + periodX) % periodX
        let x1 = (x0 + 1) % periodX
        let y0 = ((yi % periodY) + periodY) % periodY
        let y1 = (y0 + 1) % periodY
        let a = hash2D(x0, y0, seed)
        let b = hash2D(x1, y0, seed)
        let c = hash2D(x0, y1, seed)
        let d = hash2D(x1, y1, seed)
        return (a * (1.0 - su) + b * su) * (1.0 - sv) + (c * (1.0 - su) + d * su) * sv
    }

    @inline(__always)
    func periodicFbm(_ u: Double, _ v: Double, baseX: Int, baseY: Int, seed: UInt32) -> Double {
        let n1 = periodicSmoothNoise(u, v, periodX: baseX,     periodY: baseY,     seed: seed)
        let n2 = periodicSmoothNoise(u, v, periodX: baseX * 2, periodY: baseY * 2, seed: seed &+ 31)
        let n3 = periodicSmoothNoise(u, v, periodX: baseX * 4, periodY: baseY * 4, seed: seed &+ 97)
        let n4 = periodicSmoothNoise(u, v, periodX: baseX * 8, periodY: baseY * 8, seed: seed &+ 193)
        return 0.46 * n1 + 0.28 * n2 + 0.16 * n3 + 0.10 * n4
    }

    @inline(__always)
    func smoothstep(_ e0: Double, _ e1: Double, _ x: Double) -> Double {
        let t = max(0.0, min(1.0, (x - e0) / (e1 - e0)))
        return t * t * (3.0 - 2.0 * t)
    }

    let hexCols = 6 // even integer -> staggered flat-top hex grid wraps seamlessly on [0,1)^2
    let hexRows = 6

    for y in 0..<h {
        let v = Double(y) / Double(h)
        for x in 0..<w {
            let u = Double(x) / Double(w)

            // 1. Domain warp for organic marbled plasma swirls (inspired by DLC LaserLargeGreen.png)
            let warpU = (periodicFbm(u, v, baseX: 3, baseY: 3, seed: 4101) - 0.5) * 0.16
            let warpV = (periodicFbm(u, v, baseX: 3, baseY: 3, seed: 4219) - 0.5) * 0.16
            let wu = u + warpU
            let wv = v + warpV

            // 2. Layered marbled plasma clouds (slightly stretched along directional energy flow)
            let plasmaCloud = periodicFbm(wu, wv, baseX: 4, baseY: 3, seed: 4337)
            let plasmaDetail = periodicFbm(wu * 2.0 + 0.17, wv * 2.0 + 0.41, baseX: 6, baseY: 6, seed: 4451)

            // 3. Soft ridged plasma filaments (sinuous incandescent wisps inside the vapor)
            let rRaw1 = periodicSmoothNoise(wu, wv, periodX: 5, periodY: 4, seed: 4583)
            let rRaw2 = periodicSmoothNoise(wu + 0.31, wv - 0.19, periodX: 10, periodY: 8, seed: 4691)
            let ridge1 = pow(max(0.0, 1.0 - abs(2.0 * rRaw1 - 1.0)), 2.6)
            let ridge2 = pow(max(0.0, 1.0 - abs(2.0 * rRaw2 - 1.0)), 3.2)
            let filaments = 0.65 * ridge1 + 0.35 * ridge2

            // 4. Subtle directional atmospheric scan-striations (modulated by noise so never digital/rigid)
            let striationNoise = periodicSmoothNoise(u, v, periodX: 4, periodY: 16, seed: 4799)
            let scanA = 0.5 + 0.5 * sin((u * 12.0 + warpU * 3.0) * Double.pi * 2.0)
            let scanB = 0.5 + 0.5 * sin((v * 18.0 + warpV * 2.5) * Double.pi * 2.0)
            let striations = (0.60 * scanA + 0.40 * scanB) * (0.45 + 0.55 * striationNoise)

            // 5. Faint, plasma-refracted, weathered 6x6 periodic hex micro-etching
            let hWarpU = (periodicSmoothNoise(u, v, periodX: 6, periodY: 6, seed: 4903) - 0.5) * 0.012
            let hWarpV = (periodicSmoothNoise(u, v, periodX: 6, periodY: 6, seed: 5011) - 0.5) * 0.012
            let px = (u + hWarpU) * Double(hexCols)
            let py = (v + hWarpV) * Double(hexRows)
            let c0 = Int(floor(px))
            let r0 = Int(floor(py))

            var minHexDist = 10.0
            var bestCellC = 0
            var bestCellR = 0
            for dc in -1...1 {
                let c = c0 + dc
                let shiftY = ((c & 1) != 0) ? 0.5 : 0.0
                for dr in -1...1 {
                    let r = r0 + dr
                    let cx = Double(c)
                    let cy = Double(r) + shiftY
                    let ax = abs(px - cx)
                    let ay = abs(py - cy)
                    let d = max(ay * 2.0, 1.5 * ax + ay)
                    if d < minHexDist {
                        minHexDist = d
                        bestCellC = ((c % hexCols) + hexCols) % hexCols
                        bestCellR = ((r % hexRows) + hexRows) % hexRows
                    }
                }
            }
            // Soft etched edge + wide hazy bevel, weathered by periodic erosion mask so plasma washes through it
            let edgeDist = max(0.0, 1.0 - minHexDist)
            let hexSharp = 1.0 - smoothstep(0.018, 0.075, edgeDist)
            let hexGlow  = 1.0 - smoothstep(0.04, 0.24, edgeDist)
            let hexErosion = smoothstep(0.22, 0.78, periodicFbm(u + 0.13, v + 0.27, baseX: 4, baseY: 4, seed: 5119))
            let hexGrit = 0.55 + 0.45 * periodicSmoothNoise(u, v, periodX: 32, periodY: 32, seed: 5231)
            let cellTone = (hash2D(bestCellC, bestCellR, 5347) - 0.5) * 0.055
            let weatheredHex = (hexSharp * 0.62 + hexGlow * 0.38) * (0.18 + 0.82 * hexErosion) * hexGrit

            // 6. Fine painterly surface grit (subtle Barotrauma weathered texture noise)
            let fineGrain = (periodicSmoothNoise(u, v, periodX: 64, periodY: 64, seed: 5471) - 0.5) * 0.09
                          + (periodicSmoothNoise(u, v, periodX: 128, periodY: 128, seed: 5581) - 0.5) * 0.05

            // Combine layers into lush volumetric density [~0.10 .. ~0.84], mean ~0.34 (alpha ~25..215, mean ~88)
            let baseVapor = 0.14 + 0.34 * smoothstep(0.18, 0.85, plasmaCloud) + 0.12 * (plasmaDetail - 0.5)
            let density = baseVapor
                        + 0.22 * filaments
                        + 0.075 * (striations - 0.45)
                        + 0.21 * weatheredHex
                        + cellTone
                        + fineGrain

            let clamped = max(0.10, min(0.85, density))
            let alpha = UInt8(max(24, min(218, Int((clamped * 255.0).rounded()))))

            let idx = out.idx(x, y)
            out.data[idx]     = 255
            out.data[idx + 1] = 255
            out.data[idx + 2] = 255
            out.data[idx + 3] = alpha
        }
    }

    return out
}

func generateUIAtlas(artRawDir: String) -> RGBAImage {
    // 512x512 Barotrauma-authentic UI/Affliction/Upgrade/Minimap/FX atlas:
    // Directly composites all 13 bespoke 4x-supersampled art_raw/ui/*.png lossless RGBA assets
    // WITHOUT Descendants darkening (preserving strict monochrome XML tinting & dark-HUD highlights),
    // alongside procedural additive VFX textures (fx_hit_ripple, fx_glow_flare). Dead slots pruned.
    var atlas = renderTopLeft(width: 512, height: 512) { ctx in
        // Procedural VFX cell (0,256,128,128): Soft radial hit-ripple ring
        let rGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [
                cgColor(1, 1, 1, 0.0),
                cgColor(1, 1, 1, 0.12),
                cgColor(1, 1, 1, 0.95),
                cgColor(1, 1, 1, 0.40),
                cgColor(1, 1, 1, 0.0)
            ] as CFArray,
            locations: [0.0, 0.55, 0.80, 0.90, 1.0]
        )!
        ctx.drawRadialGradient(rGrad, startCenter: CGPoint(x: 64, y: 320), startRadius: 0, endCenter: CGPoint(x: 64, y: 320), endRadius: 62, options: [])

        // Procedural VFX cell (128,256,128,128): Soft directional glow flare
        let fGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [cgColor(1, 1, 1, 1.0), cgColor(1, 1, 1, 0.45), cgColor(1, 1, 1, 0.0)] as CFArray,
            locations: [0.0, 0.35, 1.0]
        )!
        ctx.drawRadialGradient(fGrad, startCenter: CGPoint(x: 192, y: 320), startRadius: 0, endCenter: CGPoint(x: 192, y: 320), endRadius: 62, options: [])
    }

    let uiDir = (artRawDir as NSString).appendingPathComponent("ui")
    let uiSlots: [(file: String, x: Int, y: Int, w: Int, h: Int)] = [
        ("affliction_energyshield_active.png",        0,   0,   128, 128),
        ("affliction_energyshield_emp_disrupted.png", 128, 0,   128, 128),
        ("minimap_shield_360.png",                    256, 0,   128, 128),
        ("minimap_shield_directional.png",            384, 0,   128, 128),
        ("upgrade_preview_emitter_small.png",         0,   128, 128, 80),
        ("upgrade_preview_emitter_large.png",         128, 128, 128, 80),
        ("upgrade_preview_core.png",                  256, 128, 128, 80),
        ("affliction_energyshield_anchored.png",      384, 128, 128, 128),
        ("upgrade_aegis_shield_capacity.png",         256, 256, 128, 128),
        ("upgrade_aegis_shield_recharge.png",         384, 256, 128, 128),
        ("upgrade_aegis_shield_efficiency.png",       0,   384, 128, 128),
        ("upgrade_aegis_shield_reboot.png",           128, 384, 128, 128),
        ("upgrade_aegis_shield_hardening.png",        256, 384, 128, 128),
        ("upgrade_aegis_capacitor_overhaul.png",      384, 384, 128, 128),
    ]

    for slot in uiSlots {
        let p = (uiDir as NSString).appendingPathComponent(slot.file)
        if let raw = RGBAImage.load(path: p) {
            let clean = removeChromaBackground(raw, hint: .magenta)
            let img = (clean.width == slot.w && clean.height == slot.h)
                ? clean
                : trimAndFit(clean, targetW: slot.w, targetH: slot.h, pad: 0)
            blit(img, into: &atlas, x: slot.x, y: slot.y)
            print("  [RAW UI]   ui/\(slot.file) (\(raw.width)x\(raw.height) -> \(slot.x),\(slot.y),\(slot.w),\(slot.h))")
        } else {
            fputs("ERROR: Missing bespoke UI icon: \(p)\n", stderr)
            exit(1)
        }
    }
    return atlas
}

// MARK: - Multi-Layer Procedural NASA-Punk Hardware Fallback Renderers
// High-detail beveled industrial hardware matching Home & Harbor Descendant aesthetics.
// Automatically bypassed whenever art_raw/<name>.png is present!

func drawMetalRect(_ ctx: CGContext, _ rect: CGRect, topHex: UInt32, botHex: UInt32, radius: CGFloat = 4, strokeHex: UInt32 = Palette.outline, lw: CGFloat = 2.0) {
    let path = CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
    ctx.saveGState()
    ctx.addPath(path); ctx.clip()
    let grad = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(), colors: [hexColor(topHex), hexColor(botHex)] as CFArray, locations: [0, 1])!
    ctx.drawLinearGradient(grad, start: CGPoint(x: rect.minX, y: rect.minY), end: CGPoint(x: rect.minX, y: rect.maxY), options: [])
    // Top specular highlight bevel
    ctx.setStrokeColor(cgColor(1, 1, 1, 0.28)); ctx.setLineWidth(1.5)
    ctx.move(to: CGPoint(x: rect.minX + radius, y: rect.minY + 1.5))
    ctx.addLine(to: CGPoint(x: rect.maxX - radius, y: rect.minY + 1.5))
    ctx.strokePath()
    ctx.restoreGState()
    ctx.addPath(path); ctx.setStrokeColor(hexColor(strokeHex)); ctx.setLineWidth(lw); ctx.strokePath()
}

func drawRivets(_ ctx: CGContext, pts: [(CGFloat, CGFloat)], r: CGFloat = 2.2) {
    for (x, y) in pts {
        ctx.setFillColor(hexColor(Palette.deepRecess))
        ctx.fillEllipse(in: CGRect(x: x - r, y: y - r, width: r * 2, height: r * 2))
        ctx.setFillColor(cgColor(1, 1, 1, 0.35))
        ctx.fillEllipse(in: CGRect(x: x - r * 0.5, y: y - r * 0.6, width: r, height: r))
    }
}

func drawGlowOrb(_ ctx: CGContext, cx: CGFloat, cy: CGFloat, r: CGFloat, hex: UInt32) {
    let grad = CGGradient(
        colorsSpace: CGColorSpaceCreateDeviceRGB(),
        colors: [hexColor(Palette.cyanCore, 1.0), hexColor(hex, 0.85), hexColor(hex, 0.0)] as CFArray,
        locations: [0.0, 0.42, 1.0]
    )!
    ctx.drawRadialGradient(grad, startCenter: CGPoint(x: cx, y: cy), startRadius: 0, endCenter: CGPoint(x: cx, y: cy), endRadius: r, options: [])
}

func fallbackHardware(_ name: String) -> RGBAImage {
    switch name {
    case "aegis_directional_shield":
        return renderTopLeft(width: 128, height: 592) { ctx in
            // Central ceramic-white/slate spine & hardlight emitter prongs
            drawMetalRect(ctx, CGRect(x: 40, y: 12, width: 48, height: 568), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 14, lw: 4)
            drawMetalRect(ctx, CGRect(x: 50, y: 40, width: 28, height: 512), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 8, lw: 3)
            // Upper & lower emitter prongs
            drawMetalRect(ctx, CGRect(x: 24, y: 58, width: 80, height: 42), topHex: Palette.titanium, botHex: Palette.slate, radius: 8, lw: 3)
            drawMetalRect(ctx, CGRect(x: 24, y: 492, width: 80, height: 42), topHex: Palette.titanium, botHex: Palette.slate, radius: 8, lw: 3)
            // Center reactor boss
            drawMetalRect(ctx, CGRect(x: 18, y: 236, width: 92, height: 120), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 16, lw: 4)
            // Vertical cyan hardlight energy strip
            ctx.setFillColor(hexColor(Palette.cyan, 0.95))
            ctx.fill(CGRect(x: 58, y: 66, width: 12, height: 460))
            drawGlowOrb(ctx, cx: 64, cy: 296, r: 44, hex: Palette.cyan)
            ctx.setStrokeColor(hexColor(Palette.cyan, 0.9)); ctx.setLineWidth(4)
            ctx.strokeEllipse(in: CGRect(x: 34, y: 266, width: 60, height: 60))
            drawRivets(ctx, pts: [(34, 79), (94, 79), (34, 513), (94, 513), (30, 252), (98, 252), (30, 340), (98, 340)], r: 3.5)
        }

    case "helios_personal_shield":
        return renderTopLeft(width: 224, height: 112) { ctx in
            // Heavy tactical waist strap
            drawMetalRect(ctx, CGRect(x: 8, y: 32, width: 208, height: 48), topHex: Palette.slate, botHex: Palette.deepRecess, radius: 10, lw: 3.5)
            // Side battery pods
            drawMetalRect(ctx, CGRect(x: 24, y: 22, width: 44, height: 68), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 8, lw: 3)
            drawMetalRect(ctx, CGRect(x: 156, y: 22, width: 44, height: 68), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 8, lw: 3)
            // Central 360 emitter buckle
            drawMetalRect(ctx, CGRect(x: 76, y: 14, width: 72, height: 84), topHex: Palette.ceramicWhite, botHex: Palette.titanium, radius: 14, lw: 4)
            ctx.setFillColor(hexColor(Palette.deepRecess))
            ctx.fillEllipse(in: CGRect(x: 88, y: 32, width: 48, height: 48))
            drawGlowOrb(ctx, cx: 112, cy: 56, r: 26, hex: Palette.cyan)
            // Side cyan conduit bars
            ctx.setFillColor(hexColor(Palette.cyan, 0.92))
            ctx.fill(CGRect(x: 34, y: 48, width: 24, height: 14))
            ctx.fill(CGRect(x: 166, y: 48, width: 24, height: 14))
            drawRivets(ctx, pts: [(86, 24), (138, 24), (86, 88), (138, 88)], r: 3)
        }

    case "sanctuary_dome_projector":
        return renderTopLeft(width: 256, height: 256) { ctx in
            // Wide tripod base feet
            drawMetalRect(ctx, CGRect(x: 22, y: 204, width: 212, height: 34), topHex: Palette.slate, botHex: Palette.deepRecess, radius: 8, lw: 4)
            drawMetalRect(ctx, CGRect(x: 48, y: 156, width: 160, height: 54), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 10, lw: 4)
            // Central projector pylon
            drawMetalRect(ctx, CGRect(x: 82, y: 78, width: 92, height: 86), topHex: Palette.ceramicWhite, botHex: Palette.titanium, radius: 12, lw: 4)
            // Top emerald emitter crystal dome
            ctx.setFillColor(hexColor(Palette.deepRecess))
            ctx.fillEllipse(in: CGRect(x: 78, y: 22, width: 100, height: 100))
            drawGlowOrb(ctx, cx: 128, cy: 72, r: 48, hex: Palette.emerald)
            ctx.setStrokeColor(hexColor(Palette.emerald, 0.95)); ctx.setLineWidth(5)
            ctx.strokeEllipse(in: CGRect(x: 84, y: 28, width: 88, height: 88))
            // Side cooling fins
            drawMetalRect(ctx, CGRect(x: 54, y: 92, width: 26, height: 58), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 5, lw: 3)
            drawMetalRect(ctx, CGRect(x: 176, y: 92, width: 26, height: 58), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 5, lw: 3)
            ctx.setFillColor(hexColor(Palette.emerald, 0.9))
            ctx.fill(CGRect(x: 102, y: 174, width: 52, height: 14))
            drawRivets(ctx, pts: [(60, 170), (196, 170), (36, 220), (220, 220)], r: 3.5)
        }

    case "vanguard_phase_harness":
        return renderTopLeft(width: 256, height: 360) { ctx in
            // Shoulder pauldrons
            drawMetalRect(ctx, CGRect(x: 18, y: 18, width: 76, height: 74), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 16, lw: 4)
            drawMetalRect(ctx, CGRect(x: 162, y: 18, width: 76, height: 74), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 16, lw: 4)
            // Main chest cuirass
            drawMetalRect(ctx, CGRect(x: 34, y: 54, width: 188, height: 210), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 22, lw: 4.5)
            // Abdominal armor segments
            drawMetalRect(ctx, CGRect(x: 54, y: 256, width: 148, height: 84), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 14, lw: 4)
            // Violet phase-capacitor core
            ctx.setFillColor(hexColor(Palette.deepRecess))
            ctx.fillEllipse(in: CGRect(x: 78, y: 102, width: 100, height: 100))
            drawGlowOrb(ctx, cx: 128, cy: 152, r: 46, hex: Palette.violet)
            ctx.setStrokeColor(hexColor(Palette.violet, 0.95)); ctx.setLineWidth(5)
            ctx.strokeEllipse(in: CGRect(x: 84, y: 108, width: 88, height: 88))
            // Rib phase bars
            ctx.setFillColor(hexColor(Palette.violet, 0.85))
            ctx.fill(CGRect(x: 74, y: 276, width: 108, height: 12))
            ctx.fill(CGRect(x: 84, y: 302, width: 88, height: 10))
            drawRivets(ctx, pts: [(50, 74), (206, 74), (50, 240), (206, 240)], r: 4)
        }

        case "aegis_prosthetic_arm":
        return renderTopLeft(width: 96, height: 264) { ctx in
            // Elbow joint at top, forearm vertical, articulated mechanical hand at bottom (matches Prosthetics.png!)
            drawMetalRect(ctx, CGRect(x: 24, y: 8, width: 48, height: 40), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 14, lw: 3)
            drawMetalRect(ctx, CGRect(x: 20, y: 40, width: 56, height: 142), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 12, lw: 3.5)
            // Forearm cyan shield emitter rail
            ctx.setFillColor(hexColor(Palette.deepRecess)); ctx.fill(CGRect(x: 34, y: 54, width: 28, height: 112))
            drawGlowOrb(ctx, cx: 48, cy: 110, r: 24, hex: Palette.cyan)
            ctx.setFillColor(hexColor(Palette.cyan, 0.95)); ctx.fill(CGRect(x: 42, y: 58, width: 12, height: 104))
            // Wrist & cybernetic hand at bottom
            drawMetalRect(ctx, CGRect(x: 26, y: 184, width: 44, height: 24), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 6, lw: 3)
            drawMetalRect(ctx, CGRect(x: 20, y: 206, width: 56, height: 48), topHex: Palette.titanium, botHex: Palette.slate, radius: 10, lw: 3)
            for fx in [28, 40, 52, 62] {
                ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(2)
                ctx.move(to: CGPoint(x: fx, y: 226)); ctx.addLine(to: CGPoint(x: fx, y: 252)); ctx.strokePath()
            }
        }

    case "aegis_blade_arm":
        return renderTopLeft(width: 96, height: 264) { ctx in
            // Elbow socket (top), tapered ceramic-white blade-housing forearm, articulated cybernetic hand (bottom)
            drawMetalRect(ctx, CGRect(x: 24, y: 8, width: 48, height: 38), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 14, lw: 3)
            drawMetalRect(ctx, CGRect(x: 22, y: 40, width: 52, height: 144), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 12, lw: 3.5)
            // Side blade-projector emitter track & cyan focusing channel
            drawMetalRect(ctx, CGRect(x: 62, y: 50, width: 18, height: 128), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 5, lw: 2.5)
            ctx.setFillColor(hexColor(Palette.deepRecess)); ctx.fill(CGRect(x: 34, y: 54, width: 20, height: 114))
            drawGlowOrb(ctx, cx: 44, cy: 112, r: 22, hex: Palette.cyan)
            ctx.setFillColor(hexColor(Palette.cyan, 0.96)); ctx.fill(CGRect(x: 40, y: 58, width: 8, height: 106))
            ctx.setFillColor(hexColor(Palette.cyanCore, 0.95)); ctx.fill(CGRect(x: 68, y: 60, width: 6, height: 108))
            // Wrist actuator & articulated cybernetic hand
            drawMetalRect(ctx, CGRect(x: 26, y: 184, width: 44, height: 22), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 6, lw: 3)
            drawMetalRect(ctx, CGRect(x: 22, y: 206, width: 52, height: 48), topHex: Palette.titanium, botHex: Palette.slate, radius: 10, lw: 3)
            for fx in [30, 41, 52, 62] {
                ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(2)
                ctx.move(to: CGPoint(x: fx, y: 226)); ctx.addLine(to: CGPoint(x: fx, y: 252)); ctx.strokePath()
            }
            drawRivets(ctx, pts: [(30, 50), (30, 172), (58, 50), (58, 172)], r: 2.4)
        }

    case "aegis_energy_blade":
        return renderTopLeft(width: 224, height: 56) { ctx in
            // Horizontal RIGHT-pointing deployed hardlight plasma blade (wrist cuff left -> glowing tapered blade right)
            drawMetalRect(ctx, CGRect(x: 6, y: 12, width: 54, height: 32), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 8, lw: 3)
            drawMetalRect(ctx, CGRect(x: 52, y: 8, width: 22, height: 40), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 5, lw: 3)
            // Emitter nozzle & energy containment core
            ctx.setFillColor(hexColor(Palette.deepRecess)); ctx.fill(CGRect(x: 16, y: 22, width: 32, height: 12))
            ctx.setFillColor(hexColor(Palette.cyan, 0.95)); ctx.fill(CGRect(x: 18, y: 24, width: 28, height: 8))
            drawGlowOrb(ctx, cx: 76, cy: 28, r: 22, hex: Palette.cyan)
            // Tapered hardlight plasma blade polygon
            let outerBlade = CGMutablePath()
            outerBlade.move(to: CGPoint(x: 72, y: 14))
            outerBlade.addLine(to: CGPoint(x: 190, y: 18))
            outerBlade.addLine(to: CGPoint(x: 218, y: 28))
            outerBlade.addLine(to: CGPoint(x: 184, y: 39))
            outerBlade.addLine(to: CGPoint(x: 72, y: 42))
            outerBlade.closeSubpath()
            ctx.addPath(outerBlade); ctx.setFillColor(hexColor(Palette.cyanDeep, 0.88)); ctx.fillPath()
            ctx.addPath(outerBlade); ctx.setStrokeColor(hexColor(Palette.cyan, 1.0)); ctx.setLineWidth(2.5); ctx.strokePath()
            // Bright inner cyan-white energy core spine
            let coreBlade = CGMutablePath()
            coreBlade.move(to: CGPoint(x: 74, y: 22))
            coreBlade.addLine(to: CGPoint(x: 188, y: 24))
            coreBlade.addLine(to: CGPoint(x: 212, y: 28))
            coreBlade.addLine(to: CGPoint(x: 184, y: 32))
            coreBlade.addLine(to: CGPoint(x: 74, y: 34))
            coreBlade.closeSubpath()
            ctx.addPath(coreBlade); ctx.setFillColor(hexColor(Palette.cyanCore, 0.98)); ctx.fillPath()
            drawRivets(ctx, pts: [(14, 18), (14, 38), (62, 16), (62, 40)], r: 2.2)
        }

    case "aegis_arc_arm":
        return renderTopLeft(width: 108, height: 264) { ctx in
            // Heavy elbow + Tesla-coil ceramic-white/slate forearm + violet arc rings + cybernetic hand
            drawMetalRect(ctx, CGRect(x: 26, y: 8, width: 56, height: 40), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 14, lw: 3)
            drawMetalRect(ctx, CGRect(x: 18, y: 40, width: 72, height: 144), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 14, lw: 3.5)
            // Recessed high-voltage capacitor chamber + brass induction coils
            drawMetalRect(ctx, CGRect(x: 32, y: 54, width: 44, height: 114), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 8, lw: 2.5)
            drawGlowOrb(ctx, cx: 54, cy: 110, r: 28, hex: Palette.violet)
            for ry in [68, 92, 116, 140] as [CGFloat] {
                drawMetalRect(ctx, CGRect(x: 24, y: ry, width: 60, height: 10), topHex: Palette.brass, botHex: 0x6E4422, radius: 3, lw: 2)
                ctx.setFillColor(hexColor(Palette.violet, 0.95)); ctx.fill(CGRect(x: 42, y: ry + 2, width: 24, height: 6))
            }
            // Wrist coupling & cybernetic hand
            drawMetalRect(ctx, CGRect(x: 30, y: 184, width: 48, height: 22), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 6, lw: 3)
            drawMetalRect(ctx, CGRect(x: 26, y: 206, width: 56, height: 48), topHex: Palette.titanium, botHex: Palette.slate, radius: 10, lw: 3)
            for fx in [34, 46, 58, 68] {
                ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(2)
                ctx.move(to: CGPoint(x: fx, y: 226)); ctx.addLine(to: CGPoint(x: fx, y: 252)); ctx.strokePath()
            }
            drawRivets(ctx, pts: [(26, 50), (82, 50), (26, 174), (82, 174)], r: 2.6)
        }

    case "aegis_arc_emitter":
        return renderTopLeft(width: 240, height: 72) { ctx in
            // Horizontal RIGHT-pointing twin-prong forearm arc/EMP disruptor barrel
            drawMetalRect(ctx, CGRect(x: 8, y: 14, width: 92, height: 44), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 10, lw: 3.5)
            // High-voltage capacitor window on rear cuff
            drawMetalRect(ctx, CGRect(x: 22, y: 24, width: 58, height: 24), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 6, lw: 2.5)
            drawGlowOrb(ctx, cx: 52, cy: 36, r: 22, hex: Palette.violet)
            ctx.setFillColor(hexColor(Palette.violet, 0.95)); ctx.fill(CGRect(x: 28, y: 31, width: 46, height: 10))
            // Brass induction collar
            drawMetalRect(ctx, CGRect(x: 94, y: 10, width: 22, height: 52), topHex: Palette.brass, botHex: 0x6E4422, radius: 5, lw: 3)
            // Upper & lower focusing arc prongs
            drawMetalRect(ctx, CGRect(x: 112, y: 12, width: 114, height: 14), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 5, lw: 2.5)
            drawMetalRect(ctx, CGRect(x: 112, y: 46, width: 114, height: 14), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 5, lw: 2.5)
            // Coil ribs & electric arc discharge channel between prongs
            for cx in [132, 162, 192] as [CGFloat] {
                ctx.setFillColor(hexColor(Palette.brass)); ctx.fill(CGRect(x: cx, y: 10, width: 8, height: 18))
                ctx.fill(CGRect(x: cx, y: 44, width: 8, height: 18))
            }
            drawGlowOrb(ctx, cx: 214, cy: 36, r: 24, hex: Palette.violet)
            ctx.setStrokeColor(hexColor(Palette.violet, 0.98)); ctx.setLineWidth(4.0)
            ctx.move(to: CGPoint(x: 116, y: 36)); ctx.addLine(to: CGPoint(x: 146, y: 30))
            ctx.addLine(to: CGPoint(x: 174, y: 41)); ctx.addLine(to: CGPoint(x: 202, y: 32))
            ctx.addLine(to: CGPoint(x: 228, y: 36)); ctx.strokePath()
            ctx.setStrokeColor(hexColor(Palette.cyanCore, 0.95)); ctx.setLineWidth(1.8)
            ctx.move(to: CGPoint(x: 116, y: 36)); ctx.addLine(to: CGPoint(x: 146, y: 30))
            ctx.addLine(to: CGPoint(x: 174, y: 41)); ctx.addLine(to: CGPoint(x: 202, y: 32))
            ctx.addLine(to: CGPoint(x: 228, y: 36)); ctx.strokePath()
            drawRivets(ctx, pts: [(16, 20), (16, 52), (88, 20), (88, 52)], r: 2.5)
        }

    case "aegis_data_blueprint":
        return renderTopLeft(width: 224, height: 96) { ctx in
            drawMetalRect(ctx, CGRect(x: 10, y: 16, width: 204, height: 64), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 10, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 26, y: 28, width: 130, height: 40), topHex: 0x0E2333, botHex: 0x091622, radius: 5, lw: 2.5)
            ctx.setFillColor(hexColor(Palette.cyan, 0.92))
            ctx.fill(CGRect(x: 36, y: 38, width: 70, height: 6))
            ctx.fill(CGRect(x: 36, y: 50, width: 104, height: 6))
            drawGlowOrb(ctx, cx: 184, cy: 48, r: 18, hex: Palette.cyan)
        }

    case "subshield_core_360", "subshield_phase_emp":
        let accent = (name == "subshield_phase_emp") ? Palette.violet : Palette.cyan
        return renderTopLeft(width: 512, height: 512) { ctx in
            // Heavy pedestal + NASA-punk octagonal housing inspired by SingularityReactor.png
            drawMetalRect(ctx, CGRect(x: 24, y: 432, width: 464, height: 58), topHex: Palette.slate, botHex: Palette.deepRecess, radius: 8, lw: 5)
            drawMetalRect(ctx, CGRect(x: 42, y: 66, width: 428, height: 374), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 28, lw: 5)
            // Top geodesic cap
            drawMetalRect(ctx, CGRect(x: 120, y: 22, width: 272, height: 54), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 18, lw: 4)
            // Side cooling louvres
            for i in 0..<5 {
                let ly = CGFloat(126 + i * 52)
                drawMetalRect(ctx, CGRect(x: 62, y: ly, width: 58, height: 32), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 5, lw: 2.5)
                drawMetalRect(ctx, CGRect(x: 392, y: ly, width: 58, height: 32), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 5, lw: 2.5)
            }
            // Central heavy circular containment ring
            ctx.setFillColor(hexColor(Palette.titanium))
            ctx.fillEllipse(in: CGRect(x: 116, y: 112, width: 280, height: 280))
            ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(5)
            ctx.strokeEllipse(in: CGRect(x: 116, y: 112, width: 280, height: 280))
            ctx.setFillColor(hexColor(Palette.deepRecess))
            ctx.fillEllipse(in: CGRect(x: 146, y: 142, width: 220, height: 220))
            // Glowing segmented ring + core orb
            drawGlowOrb(ctx, cx: 256, cy: 252, r: 108, hex: accent)
            ctx.setStrokeColor(hexColor(accent, 0.98)); ctx.setLineWidth(10)
            ctx.setLineDash(phase: 0, lengths: [18, 10])
            ctx.strokeEllipse(in: CGRect(x: 162, y: 158, width: 188, height: 188))
            ctx.setLineDash(phase: 0, lengths: [])
            // Inner hex cage
            let hp = CGMutablePath()
            for k in 0..<6 {
                let a = CGFloat(k) * CGFloat.pi / 3.0
                let pt = CGPoint(x: 256 + cos(a) * 56, y: 252 + sin(a) * 56)
                if k == 0 { hp.move(to: pt) } else { hp.addLine(to: pt) }
            }
            hp.closeSubpath()
            ctx.addPath(hp); ctx.setStrokeColor(hexColor(Palette.cyanCore, 0.95)); ctx.setLineWidth(5); ctx.strokePath()
            drawRivets(ctx, pts: [(64, 90), (448, 90), (64, 412), (448, 412), (144, 44), (368, 44)], r: 5)
        }

    case "subshield_breachseal":
        return renderTopLeft(width: 256, height: 256) { ctx in
            drawMetalRect(ctx, CGRect(x: 22, y: 22, width: 212, height: 212), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 20, lw: 4.5)
            drawMetalRect(ctx, CGRect(x: 42, y: 42, width: 172, height: 172), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 14, lw: 3.5)
            // Emerald stabilizer dish
            drawGlowOrb(ctx, cx: 128, cy: 128, r: 68, hex: Palette.emerald)
            ctx.setStrokeColor(hexColor(Palette.emerald, 0.95)); ctx.setLineWidth(6)
            ctx.strokeEllipse(in: CGRect(x: 72, y: 72, width: 112, height: 112))
            // 4 diagonal emitter arms
            ctx.setStrokeColor(hexColor(Palette.titanium)); ctx.setLineWidth(10)
            for (x1, y1, x2, y2) in [(48, 48, 94, 94), (208, 48, 162, 94), (48, 208, 94, 162), (208, 208, 162, 162)] as [(CGFloat, CGFloat, CGFloat, CGFloat)] {
                ctx.move(to: CGPoint(x: x1, y: y1)); ctx.addLine(to: CGPoint(x: x2, y: y2))
            }
            ctx.strokePath()
            drawRivets(ctx, pts: [(38, 38), (218, 38), (38, 218), (218, 218)], r: 4)
        }

    case "subshield_capacitor", "subshield_capacitor_loader":
        return renderTopLeft(width: 256, height: 320) { ctx in
            // Reserves top strip for native Barotrauma PowerContainer charge indicator!
            drawMetalRect(ctx, CGRect(x: 18, y: 12, width: 220, height: 296), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 16, lw: 4.5)
            // Top dark recess for charge bar
            drawMetalRect(ctx, CGRect(x: 48, y: 24, width: 160, height: 28), topHex: Palette.deepRecess, botHex: Palette.deepRecess, radius: 4, lw: 2.5)
            // 3 vertical high-voltage capacitor cells
            for cx in [44, 102, 160] as [CGFloat] {
                drawMetalRect(ctx, CGRect(x: cx, y: 72, width: 52, height: 196), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 10, lw: 3)
                ctx.setFillColor(hexColor(Palette.cyan, 0.9))
                ctx.fill(CGRect(x: cx + 16, y: 88, width: 20, height: 164))
                drawGlowOrb(ctx, cx: cx + 26, cy: 170, r: 30, hex: Palette.cyan)
            }
            // Loader collar highlight if capacitor loader
            if name == "subshield_capacitor_loader" {
                drawMetalRect(ctx, CGRect(x: 34, y: 266, width: 188, height: 30), topHex: Palette.brass, botHex: 0x7A4E2A, radius: 6, lw: 3)
            }
            drawRivets(ctx, pts: [(32, 30), (224, 30), (32, 290), (224, 290)], r: 4)
        }

    case "subshield_console":
        return renderTopLeft(width: 320, height: 256) { ctx in
            drawMetalRect(ctx, CGRect(x: 14, y: 16, width: 292, height: 224), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 16, lw: 4.5)
            // Tactical display screen
            drawMetalRect(ctx, CGRect(x: 32, y: 34, width: 256, height: 142), topHex: 0x0B1E2C, botHex: 0x07131D, radius: 8, lw: 3.5)
            // Wireframe sub ellipse + shield arcs on screen
            ctx.setStrokeColor(hexColor(Palette.cyan, 0.92)); ctx.setLineWidth(3.5)
            ctx.strokeEllipse(in: CGRect(x: 74, y: 62, width: 172, height: 86))
            ctx.setLineWidth(2.0); ctx.setStrokeColor(hexColor(Palette.emerald, 0.85))
            ctx.strokeEllipse(in: CGRect(x: 98, y: 78, width: 124, height: 54))
            // Lower keypad & indicator LEDs
            drawMetalRect(ctx, CGRect(x: 36, y: 190, width: 170, height: 34), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 5, lw: 2.5)
            for bx in stride(from: 46, through: 186, by: 22) {
                ctx.setFillColor(hexColor(Palette.cyan, 0.85))
                ctx.fill(CGRect(x: bx, y: 200, width: 14, height: 14))
            }
            drawGlowOrb(ctx, cx: 252, cy: 207, r: 16, hex: Palette.emerald)
        }

    case "subshield_emitter_small_base", "subshield_emitter_large_base":
        let isLarge = (name == "subshield_emitter_large_base")
        let w = isLarge ? 448 : 256
        let h = isLarge ? 384 : 256
        return renderTopLeft(width: w, height: h) { ctx in
            // Semicircular industrial turret cradle sitting at bottom (matches CuttingLaserTurret.png!)
            let cx = CGFloat(w) * 0.5
            let baseY = CGFloat(h) - 20
            let rad = CGFloat(w) * 0.42
            ctx.saveGState()
            let dome = CGMutablePath()
            dome.addArc(center: CGPoint(x: cx, y: baseY - 22), radius: rad, startAngle: CGFloat.pi, endAngle: 0, clockwise: false)
            dome.closeSubpath()
            ctx.addPath(dome); ctx.clip()
            let grad = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(), colors: [hexColor(Palette.titanium), hexColor(Palette.darkSteel)] as CFArray, locations: [0, 1])!
            ctx.drawLinearGradient(grad, start: CGPoint(x: 0, y: baseY - 22 - rad), end: CGPoint(x: 0, y: baseY), options: [])
            ctx.restoreGState()
            ctx.addPath(dome); ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(4.5); ctx.strokePath()
            // Inner concentric bearing ring
            ctx.setStrokeColor(hexColor(Palette.cyan, 0.75)); ctx.setLineWidth(4)
            ctx.addArc(center: CGPoint(x: cx, y: baseY - 22), radius: rad * 0.65, startAngle: CGFloat.pi, endAngle: 0, clockwise: false)
            ctx.strokePath()
            // Heavy chamfered hull mount flange
            drawMetalRect(ctx, CGRect(x: 10, y: baseY - 26, width: CGFloat(w) - 20, height: 34), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 6, lw: 4)
            drawRivets(ctx, pts: [(28, baseY - 10), (CGFloat(w) - 28, baseY - 10), (cx - rad * 0.5, baseY - 10), (cx + rad * 0.5, baseY - 10)], r: 4)
        }

    case "subshield_emitter_small_barrel", "subshield_emitter_large_barrel":
        let isLarge = (name == "subshield_emitter_large_barrel")
        let w = isLarge ? 256 : 128
        let h = isLarge ? 384 : 256
        return renderTopLeft(width: w, height: h) { ctx in
            // UP-pointing symmetrical twin-prong shield emitter dish (matches CuttingLaserTurret.png orientation!)
            let cx = CGFloat(w) * 0.5
            // Rear turret housing block
            drawMetalRect(ctx, CGRect(x: cx - CGFloat(w) * 0.34, y: CGFloat(h) * 0.52, width: CGFloat(w) * 0.68, height: CGFloat(h) * 0.42), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 14, lw: 4)
            // Twin focusing rails pointing UP
            let prongW = CGFloat(w) * 0.22
            drawMetalRect(ctx, CGRect(x: cx - CGFloat(w) * 0.36, y: 18, width: prongW, height: CGFloat(h) * 0.56), topHex: Palette.ceramicWhite, botHex: Palette.darkSteel, radius: 8, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: cx + CGFloat(w) * 0.14, y: 18, width: prongW, height: CGFloat(h) * 0.56), topHex: Palette.ceramicWhite, botHex: Palette.darkSteel, radius: 8, lw: 3.5)
            // Central concave parabolic emitter dish pointing UP
            ctx.setStrokeColor(hexColor(Palette.cyan, 0.98)); ctx.setLineWidth(isLarge ? 10 : 6)
            ctx.addArc(center: CGPoint(x: cx, y: CGFloat(h) * 0.26), radius: CGFloat(w) * 0.28, startAngle: CGFloat.pi * 0.15, endAngle: CGFloat.pi * 0.85, clockwise: false)
            ctx.strokePath()
            drawGlowOrb(ctx, cx: cx, cy: CGFloat(h) * 0.34, r: CGFloat(w) * 0.30, hex: Palette.cyan)
            // Central core conduit
            ctx.setFillColor(hexColor(Palette.cyan, 0.95))
            ctx.fill(CGRect(x: cx - (isLarge ? 12 : 6), y: CGFloat(h) * 0.24, width: isLarge ? 24 : 12, height: CGFloat(h) * 0.48))
        }

    case "subshield_retrofit_small", "subshield_retrofit_large":
        let isLarge = (name == "subshield_retrofit_large")
        let w = isLarge ? 320 : 256
        let h = isLarge ? 112 : 96
        return renderTopLeft(width: w, height: h) { ctx in
            // Low-profile exterior hull-clamp emitter inspired by dischargecoil
            drawMetalRect(ctx, CGRect(x: 8, y: CGFloat(h) - 40, width: CGFloat(w) - 16, height: 32), topHex: Palette.slate, botHex: Palette.deepRecess, radius: 8, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 34, y: 20, width: CGFloat(w) - 68, height: CGFloat(h) - 48), topHex: Palette.ceramicWhite, botHex: Palette.titanium, radius: 14, lw: 3.5)
            // Glowing arc emitter strip along top
            ctx.setFillColor(hexColor(Palette.cyan, 0.95))
            ctx.fill(CGRect(x: 56, y: 14, width: CGFloat(w) - 112, height: 14))
            drawGlowOrb(ctx, cx: CGFloat(w) * 0.5, cy: 26, r: isLarge ? 38 : 28, hex: Palette.cyan)
            drawRivets(ctx, pts: [(24, CGFloat(h) - 24), (CGFloat(w) - 24, CGFloat(h) - 24), (50, CGFloat(h) * 0.5), (CGFloat(w) - 50, CGFloat(h) * 0.5)], r: 3.5)
        }

    case "helios_personal_shield_side":
        return renderTopLeft(width: 224, height: 112) { ctx in
            // Compact curved side-profile hip-wrap belt (facing RIGHT)
            drawMetalRect(ctx, CGRect(x: 24, y: 26, width: 58, height: 60), topHex: Palette.slate, botHex: Palette.deepRecess, radius: 14, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 138, y: 30, width: 62, height: 52), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 12, lw: 3.5)
            ctx.setFillColor(hexColor(Palette.ceramicWhite))
            ctx.fillEllipse(in: CGRect(x: 68, y: 12, width: 88, height: 88))
            ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(4)
            ctx.strokeEllipse(in: CGRect(x: 68, y: 12, width: 88, height: 88))
            ctx.setFillColor(hexColor(Palette.deepRecess))
            ctx.fillEllipse(in: CGRect(x: 84, y: 28, width: 56, height: 56))
            drawGlowOrb(ctx, cx: 112, cy: 56, r: 28, hex: Palette.cyan)
        }

    case "vanguard_phase_harness_side":
        return renderTopLeft(width: 256, height: 360) { ctx in
            // Side-profile armor carapace facing RIGHT (spine left, chest & abdomen guard right, armhole cutout upper-left)
            drawMetalRect(ctx, CGRect(x: 34, y: 40, width: 176, height: 240), topHex: Palette.ceramicWhite, botHex: Palette.slate, radius: 34, lw: 4.5)
            drawMetalRect(ctx, CGRect(x: 156, y: 210, width: 58, height: 130), topHex: Palette.ceramicWhite, botHex: Palette.titanium, radius: 14, lw: 4)
            // Armhole cutout on upper-left
            ctx.setBlendMode(.clear)
            ctx.fillEllipse(in: CGRect(x: 64, y: 74, width: 78, height: 96))
            ctx.setBlendMode(.normal)
            ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(4)
            ctx.strokeEllipse(in: CGRect(x: 64, y: 74, width: 78, height: 96))
            // Violet phase vents along right chest
            drawGlowOrb(ctx, cx: 184, cy: 176, r: 26, hex: Palette.violet)
            ctx.setFillColor(hexColor(Palette.violet, 0.95))
            ctx.fill(CGRect(x: 162, y: 168, width: 38, height: 12))
            ctx.fill(CGRect(x: 152, y: 214, width: 34, height: 10))
        }

    case "aegis_combat_suit_helmet", "aegis_abyss_suit_helmet":
        let isAbyss = (name == "aegis_abyss_suit_helmet")
        let accent = isAbyss ? Palette.violet : Palette.cyan
        let topShell = isAbyss ? Palette.slate : Palette.ceramicWhite
        let botShell = isAbyss ? Palette.deepRecess : Palette.slate
        return renderTopLeft(width: 224, height: 224) { ctx in
            // RIGHT-facing sealed EVA diving helmet with brow headlamp + glowing visor
            drawMetalRect(ctx, CGRect(x: 24, y: 24, width: 176, height: 176), topHex: topShell, botHex: botShell, radius: 74, lw: 4.5)
            // Collar seal ring
            drawMetalRect(ctx, CGRect(x: 42, y: 176, width: 140, height: 28), topHex: isAbyss ? Palette.brass : Palette.titanium, botHex: Palette.darkSteel, radius: 8, lw: 3.5)
            // Brow headlamp housing on upper-right
            drawMetalRect(ctx, CGRect(x: 142, y: 26, width: 42, height: 26), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 6, lw: 3)
            drawGlowOrb(ctx, cx: 176, cy: 39, r: 12, hex: Palette.cyanCore)
            // Visor viewport facing right
            drawMetalRect(ctx, CGRect(x: 102, y: 66, width: 92, height: 78), topHex: Palette.deepRecess, botHex: Palette.outline, radius: 22, lw: 3.5)
            drawGlowOrb(ctx, cx: 152, cy: 105, r: 40, hex: accent)
            drawMetalRect(ctx, CGRect(x: 112, y: 76, width: 74, height: 58), topHex: accent, botHex: isAbyss ? Palette.violetDeep : Palette.cyanDeep, radius: 16, lw: 2.5)
        }

    case "aegis_combat_suit_torso_side", "aegis_abyss_suit_torso_side":
        let isAbyss = (name == "aegis_abyss_suit_torso_side")
        let accent = isAbyss ? Palette.violet : Palette.cyan
        let topPlate = isAbyss ? Palette.slate : Palette.ceramicWhite
        let botPlate = isAbyss ? Palette.deepRecess : Palette.slate
        return renderTopLeft(width: 256, height: 360) { ctx in
            // RIGHT-facing diving suit shield carapace + dorsal capacitor pack
            drawMetalRect(ctx, CGRect(x: 16, y: 64, width: 64, height: 184), topHex: isAbyss ? Palette.brass : Palette.titanium, botHex: Palette.darkSteel, radius: 16, lw: 4)
            drawMetalRect(ctx, CGRect(x: 56, y: 40, width: 166, height: 244), topHex: topPlate, botHex: botPlate, radius: 34, lw: 4.5)
            drawMetalRect(ctx, CGRect(x: 150, y: 214, width: 62, height: 124), topHex: topPlate, botHex: Palette.darkSteel, radius: 14, lw: 4)
            // Armhole cutout
            ctx.setBlendMode(.clear)
            ctx.fillEllipse(in: CGRect(x: 78, y: 78, width: 76, height: 94))
            ctx.setBlendMode(.normal)
            ctx.setStrokeColor(hexColor(Palette.outline)); ctx.setLineWidth(4)
            ctx.strokeEllipse(in: CGRect(x: 78, y: 78, width: 76, height: 94))
            // Glowing chest + dorsal shield emitters
            drawGlowOrb(ctx, cx: 188, cy: 174, r: 28, hex: accent)
            ctx.setFillColor(hexColor(accent, 0.95))
            ctx.fill(CGRect(x: 164, y: 166, width: 42, height: 14))
            ctx.fill(CGRect(x: 34, y: 102, width: 14, height: 108))
        }

    case "aegis_combat_suit_standing", "aegis_abyss_suit_standing":
        let isAbyss = (name == "aegis_abyss_suit_standing")
        let accent = isAbyss ? Palette.violet : Palette.cyan
        let topPlate = isAbyss ? Palette.slate : Palette.ceramicWhite
        let botPlate = isAbyss ? Palette.deepRecess : Palette.slate
        return renderTopLeft(width: 256, height: 512) { ctx in
            // Upright front-facing EVA diving suit silhouette
            drawMetalRect(ctx, CGRect(x: 88, y: 18, width: 80, height: 82), topHex: topPlate, botHex: botPlate, radius: 34, lw: 4)
            drawMetalRect(ctx, CGRect(x: 102, y: 38, width: 52, height: 34), topHex: accent, botHex: isAbyss ? Palette.violetDeep : Palette.cyanDeep, radius: 12, lw: 2.5)
            // Torso & pauldrons
            drawMetalRect(ctx, CGRect(x: 42, y: 102, width: 172, height: 148), topHex: topPlate, botHex: botPlate, radius: 24, lw: 4)
            drawGlowOrb(ctx, cx: 128, cy: 164, r: 30, hex: accent)
            ctx.setFillColor(hexColor(accent, 0.95)); ctx.fillEllipse(in: CGRect(x: 112, y: 148, width: 32, height: 32))
            // Arms
            drawMetalRect(ctx, CGRect(x: 24, y: 132, width: 34, height: 156), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 12, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 198, y: 132, width: 34, height: 156), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 12, lw: 3.5)
            // Legs & boots
            drawMetalRect(ctx, CGRect(x: 68, y: 248, width: 50, height: 210), topHex: topPlate, botHex: Palette.darkSteel, radius: 14, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 138, y: 248, width: 50, height: 210), topHex: topPlate, botHex: Palette.darkSteel, radius: 14, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 58, y: 452, width: 62, height: 42), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 10, lw: 3.5)
            drawMetalRect(ctx, CGRect(x: 136, y: 452, width: 62, height: 42), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 10, lw: 3.5)
        }

    case "aegis_combat_suit_leg_side", "aegis_abyss_suit_leg_side":
        let isAbyss = (name == "aegis_abyss_suit_leg_side")
        let accent = isAbyss ? Palette.violet : Palette.cyan
        let topPlate = isAbyss ? Palette.slate : Palette.ceramicWhite
        let botPlate = isAbyss ? Palette.deepRecess : Palette.slate
        return renderTopLeft(width: 180, height: 480) { ctx in
            // RIGHT-facing armored diving suit leg: thigh (0..44%), knee/greave (42..84%), heavy boot (80..100%)
            drawMetalRect(ctx, CGRect(x: 42, y: 12, width: 92, height: 196), topHex: topPlate, botHex: botPlate, radius: 26, lw: 4)
            // Knee joint guard facing right
            drawMetalRect(ctx, CGRect(x: 52, y: 196, width: 88, height: 52), topHex: isAbyss ? Palette.brass : Palette.titanium, botHex: Palette.darkSteel, radius: 14, lw: 3.5)
            // Armored shin/greave
            drawMetalRect(ctx, CGRect(x: 52, y: 238, width: 76, height: 158), topHex: topPlate, botHex: Palette.darkSteel, radius: 18, lw: 4)
            ctx.setFillColor(hexColor(accent, 0.90))
            ctx.fill(CGRect(x: 112, y: 266, width: 8, height: 84))
            // Heavy weighted diving boot facing right
            drawMetalRect(ctx, CGRect(x: 34, y: 386, width: 126, height: 78), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 18, lw: 4)
            drawMetalRect(ctx, CGRect(x: 30, y: 446, width: 134, height: 20), topHex: Palette.slate, botHex: Palette.outline, radius: 6, lw: 3)
        }

    case "aegis_combat_suit_arm_side", "aegis_abyss_suit_arm_side":
        let isAbyss = (name == "aegis_abyss_suit_arm_side")
        let accent = isAbyss ? Palette.violet : Palette.cyan
        let topPlate = isAbyss ? Palette.slate : Palette.ceramicWhite
        let botPlate = isAbyss ? Palette.deepRecess : Palette.slate
        return renderTopLeft(width: 160, height: 420) { ctx in
            // RIGHT-facing armored diving suit arm: pauldron+upper arm (0..46%), forearm (44..78%), gauntlet (76..100%)
            drawMetalRect(ctx, CGRect(x: 30, y: 12, width: 100, height: 176), topHex: topPlate, botHex: botPlate, radius: 28, lw: 4)
            drawMetalRect(ctx, CGRect(x: 42, y: 176, width: 76, height: 142), topHex: Palette.titanium, botHex: Palette.darkSteel, radius: 18, lw: 3.5)
            ctx.setFillColor(hexColor(accent, 0.90))
            ctx.fill(CGRect(x: 100, y: 196, width: 8, height: 86))
            // Articulated diving gauntlet/glove
            drawMetalRect(ctx, CGRect(x: 48, y: 314, width: 64, height: 92), topHex: Palette.darkSteel, botHex: Palette.deepRecess, radius: 16, lw: 3.5)
        }

    case "aegis_combat_suit_waist_side", "aegis_abyss_suit_waist_side":
        let isAbyss = (name == "aegis_abyss_suit_waist_side")
        let accent = isAbyss ? Palette.violet : Palette.cyan
        let topPlate = isAbyss ? Palette.slate : Palette.ceramicWhite
        let botPlate = isAbyss ? Palette.deepRecess : Palette.slate
        return renderTopLeft(width: 240, height: 140) { ctx in
            // RIGHT-facing armored pelvic belt / hip seal assembly
            drawMetalRect(ctx, CGRect(x: 24, y: 18, width: 192, height: 104), topHex: topPlate, botHex: botPlate, radius: 26, lw: 4)
            drawMetalRect(ctx, CGRect(x: 34, y: 26, width: 172, height: 34), topHex: isAbyss ? Palette.brass : Palette.titanium, botHex: Palette.darkSteel, radius: 10, lw: 3)
            ctx.setFillColor(hexColor(accent, 0.90))
            ctx.fill(CGRect(x: 156, y: 36, width: 32, height: 14))
        }

    default:
        return RGBAImage(width: 128, height: 128)
    }
}

// MARK: - Raw Art Loader (Prefers art_raw/<name>.png|.jpg|.jpeg, Falls Back to Procedural Hardware)

func loadHardware(_ name: String, artRawDir: String, hint: ChromaHint = .magenta, normalize: Bool = true) -> (img: RGBAImage, fromRaw: Bool, ext: String) {
    for ext in ["png", "jpg", "jpeg"] {
        let p = (artRawDir as NSString).appendingPathComponent("\(name).\(ext)")
        if FileManager.default.fileExists(atPath: p), let raw = RGBAImage.load(path: p) {
            let clean = removeChromaBackground(raw, hint: hint)
            let seed = UInt32(truncatingIfNeeded: name.utf8.reduce(5381) { ($0 &* 33) &+ UInt64($1) })
            let graded = normalize ? applyDescendantsNormalization(clean, seed: seed) : clean
            return (graded, true, ext)
        }
    }
    return (fallbackHardware(name), false, "proc")
}

// MARK: - Main Packing Pipeline

let rootDir: String
if CommandLine.arguments.count > 1 {
    rootDir = CommandLine.arguments[1]
} else {
    let cwd = FileManager.default.currentDirectoryPath
    rootDir = cwd.hasSuffix("AegisEnergyShields") ? cwd : (cwd as NSString).appendingPathComponent("AegisEnergyShields")
}

let artRawDir = (rootDir as NSString).appendingPathComponent("art_raw")
let outDir    = (rootDir as NSString).appendingPathComponent("mod/Content/Textures")
try? FileManager.default.createDirectory(atPath: outDir, withIntermediateDirectories: true)

print("=== Aegis Energy Shields Sprite Packer ===")
print("art_raw: \(artRawDir)")
print("output : \(outDir)")

var rawCount = 0
var fallbackCount = 0
func fetch(_ name: String, hint: ChromaHint = .magenta, normalize: Bool = true) -> RGBAImage {
    let res = loadHardware(name, artRawDir: artRawDir, hint: hint, normalize: normalize)
    if res.fromRaw {
        rawCount += 1
        print("  [RAW]      \(name).\(res.ext) (\(res.img.width)x\(res.img.height))")
    } else {
        fallbackCount += 1
        print("  [FALLBACK] \(name) (\(res.img.width)x\(res.img.height))")
    }
    return res.img
}

// Fetch all 39 hardware/suit/retracted/world sprites
let sAegisDir      = fetch("aegis_directional_shield", hint: .magenta)
let sHelios        = fetch("helios_personal_shield", hint: .magenta)
let sHeliosSide    = fetch("helios_personal_shield_side", hint: .magenta)
let sSanctuary     = fetch("sanctuary_dome_projector", hint: .magenta)
let sVanguard      = fetch("vanguard_phase_harness", hint: .green)
let sVanguardSide  = fetch("vanguard_phase_harness_side", hint: .green)
let sProsthetic    = fetch("aegis_prosthetic_arm", hint: .magenta)
let sBladeArm      = fetch("aegis_blade_arm", hint: .magenta)
let sBladeRetract  = fetch("blade_arm_retracted", hint: .magenta)
// Energy blade skips global normalization so bright white-cyan plasma stays intact for splitBladeHiltAndWhitePlasma;
// hilt is normalized cleanly after splitting.
let sEnergyBlade   = fetch("aegis_energy_blade", hint: .magenta, normalize: false)
let sArcArm        = fetch("aegis_arc_arm", hint: .green)
let sArcRetract    = fetch("arc_arm_retracted", hint: .green)
let sArcEmitter    = fetch("aegis_arc_emitter", hint: .green, normalize: false)
let sCombatHelm    = fetch("aegis_combat_suit_helmet", hint: .magenta)
let sCombatTorso   = fetch("aegis_combat_suit_torso_side", hint: .magenta)
let sCombatStand   = fetch("aegis_combat_suit_standing", hint: .magenta)
let sCombatWorld   = fetch("aegis_combat_suit_world", hint: .magenta)
let sCombatLeg     = fetch("aegis_combat_suit_leg_side", hint: .magenta)
let sCombatArm     = fetch("aegis_combat_suit_arm_side", hint: .magenta)
let sCombatWaist   = fetch("aegis_combat_suit_waist_side", hint: .magenta)
let sAbyssHelm     = fetch("aegis_abyss_suit_helmet", hint: .green)
let sAbyssTorso    = fetch("aegis_abyss_suit_torso_side", hint: .green)
let sAbyssStand    = fetch("aegis_abyss_suit_standing", hint: .green)
let sAbyssWorld    = fetch("aegis_abyss_suit_world", hint: .green)
let sAbyssLeg      = fetch("aegis_abyss_suit_leg_side", hint: .green)
let sAbyssArm      = fetch("aegis_abyss_suit_arm_side", hint: .green)
let sAbyssWaist    = fetch("aegis_abyss_suit_waist_side", hint: .green)
let sDataDrive     = fetch("aegis_data_blueprint", hint: .magenta)
let sCore360       = fetch("subshield_core_360", hint: .magenta)
let sPhaseEmp      = fetch("subshield_phase_emp", hint: .green)
let sBreachSeal    = fetch("subshield_breachseal", hint: .magenta)
let sCapacitor     = fetch("subshield_capacitor", hint: .magenta)
let sConsole       = fetch("subshield_console", hint: .magenta)
let sEmitSmBase    = fetch("subshield_emitter_small_base", hint: .magenta)
let sEmitSmBarrel  = fetch("subshield_emitter_small_barrel", hint: .magenta)
let sEmitLgBase    = fetch("subshield_emitter_large_base", hint: .magenta)
let sEmitLgBarrel  = fetch("subshield_emitter_large_barrel", hint: .magenta)
let sRetroSmall          = fetch("subshield_retrofit_small", hint: .magenta)
let sRetroLarge          = fetch("subshield_retrofit_large", hint: .magenta)
let sTurretMountSmall    = fetch("bastion_mount_collar_small", hint: .magenta)
let sTurretMountLarge    = fetch("bastion_mount_collar_large", hint: .magenta)
let sTurretModSmall      = fetch("bastion_turret_module_small", hint: .magenta)
let sTurretModLarge      = fetch("bastion_turret_module_large", hint: .magenta)

// Dedicated capacitor loader icon: weathered Descendants gunmetal + oxidized copper hardpoint feed manifold
let sCapLoader: RGBAImage = {
    let res = loadHardware("subshield_capacitor_loader", artRawDir: artRawDir, hint: .magenta)
    if res.fromRaw {
        rawCount += 1
        return res.img
    }
    var base = trimAndFit(sCapacitor, targetW: 128, targetH: 160, pad: 6)
    let collar = renderTopLeft(width: 128, height: 160) { ctx in
        // Heavy dark-gunmetal hardpoint mounting baseplate + twin oxidized copper ammo-bus couplings
        drawMetalRect(ctx, CGRect(x: 10, y: 128, width: 108, height: 26), topHex: 0x48525C, botHex: 0x222830, radius: 4, strokeHex: 0x12161C, lw: 2.0)
        drawMetalRect(ctx, CGRect(x: 14, y: 132, width: 22, height: 18), topHex: 0x8F6038, botHex: 0x4D311B, radius: 3, strokeHex: 0x161B22, lw: 1.5)
        drawMetalRect(ctx, CGRect(x: 92, y: 132, width: 22, height: 18), topHex: 0x8F6038, botHex: 0x4D311B, radius: 3, strokeHex: 0x161B22, lw: 1.5)
        // Recessed horizontal marine-cyan feed bus slot + corner rivets
        ctx.setFillColor(hexColor(0x141A20, 1.0))
        ctx.fill(CGRect(x: 42, y: 136, width: 44, height: 10))
        ctx.setFillColor(hexColor(Palette.cyan, 0.85))
        ctx.fill(CGRect(x: 45, y: 139, width: 38, height: 4))
        // Twin top hardpoint lock clamps visually distinguishing loader from standalone bank
        drawMetalRect(ctx, CGRect(x: 18, y: 6, width: 18, height: 14), topHex: 0x6A747E, botHex: 0x2E3640, radius: 2, strokeHex: 0x12161C, lw: 1.5)
        drawMetalRect(ctx, CGRect(x: 92, y: 6, width: 18, height: 14), topHex: 0x6A747E, botHex: 0x2E3640, radius: 2, strokeHex: 0x12161C, lw: 1.5)
        drawRivets(ctx, pts: [(25, 141), (103, 141), (27, 13), (101, 13)], r: 1.8)
    }
    blit(collar, into: &base, x: 0, y: 0)
    return applyDescendantsNormalization(base, seed: 777)
}()

var manifest: [String: [String: [Int]]] = [:]
func record(_ atlas: String, _ key: String, _ x: Int, _ y: Int, _ w: Int, _ h: Int) {
    manifest[atlas, default: [:]][key] = [x, y, w, h]
}

// -----------------------------------------------------------------------------
// 1. PersonalShields.png (1024x512)
//    Left half (0..512): Frontal/world sprites (floors, storage, held)
//    Right half (512..1024): Dedicated RIGHT-facing side-profile worn sprites
// -----------------------------------------------------------------------------
var personalAtlas = RGBAImage(width: 1024, height: 512)

let pAegisIntact = trimAndFit(sAegisDir, targetW: 64, targetH: 296, pad: 2)
let pAegisBroken = makeDamagedVariant(pAegisIntact, severe: true, seed: 101)
let pAegisGlow   = makeEmissiveGlow(pAegisIntact, accentHex: Palette.cyan)
blit(pAegisIntact, into: &personalAtlas, x: 0, y: 0);   record("PersonalShields.png", "aegis_directional_intact", 0, 0, 64, 296)
blit(pAegisBroken, into: &personalAtlas, x: 64, y: 0);  record("PersonalShields.png", "aegis_directional_broken", 64, 0, 64, 296)
blit(pAegisGlow,   into: &personalAtlas, x: 128, y: 0); record("PersonalShields.png", "aegis_directional_emissive", 128, 0, 64, 296)

let pHeliosIntact = trimAndFit(sHelios, targetW: 112, targetH: 56, pad: 2)
let pHeliosGlow   = makeEmissiveGlow(pHeliosIntact, accentHex: Palette.cyan)
blit(pHeliosIntact, into: &personalAtlas, x: 192, y: 0);  record("PersonalShields.png", "helios_belt_intact", 192, 0, 112, 56)
blit(pHeliosGlow,   into: &personalAtlas, x: 192, y: 64); record("PersonalShields.png", "helios_belt_emissive", 192, 64, 112, 56)

let pSancIntact = trimAndFit(sSanctuary, targetW: 128, targetH: 128, pad: 2, alignBottom: true)
let pSancGlow   = makeEmissiveGlow(pSancIntact, accentHex: Palette.emerald)
let pSancBroken = makeDamagedVariant(pSancIntact, severe: true, seed: 202)
blit(pSancIntact, into: &personalAtlas, x: 192, y: 128); record("PersonalShields.png", "sanctuary_intact", 192, 128, 128, 128)
blit(pSancGlow,   into: &personalAtlas, x: 192, y: 256); record("PersonalShields.png", "sanctuary_emissive", 192, 256, 128, 128)
blit(pSancBroken, into: &personalAtlas, x: 192, y: 384); record("PersonalShields.png", "sanctuary_broken", 192, 384, 128, 128)

let pVangIntact = trimAndFit(sVanguard, targetW: 128, targetH: 180, pad: 2)
let pVangGlow   = makeEmissiveGlow(pVangIntact, accentHex: Palette.violet)
blit(pVangIntact, into: &personalAtlas, x: 320, y: 0);   record("PersonalShields.png", "vanguard_intact", 320, 0, 128, 180)
blit(pVangGlow,   into: &personalAtlas, x: 320, y: 256); record("PersonalShields.png", "vanguard_emissive", 320, 256, 128, 180)

let pProstWorld   = trimAndFit(sProsthetic, targetW: 32, targetH: 88, pad: 1)
let pProstForearm = trimAndFit(cropFraction(sProsthetic, yStart: 0.0, yEnd: 0.72), targetW: 24, targetH: 56, pad: 1)
let pProstHand    = trimAndFit(cropFraction(sProsthetic, yStart: 0.70, yEnd: 1.0), targetW: 24, targetH: 24, pad: 1)
let pProstGlow    = makeEmissiveGlow(pProstForearm, accentHex: Palette.cyan)
blit(pProstWorld,   into: &personalAtlas, x: 0, y: 304);  record("PersonalShields.png", "prosthetic_world", 0, 304, 32, 88)
blit(pProstForearm, into: &personalAtlas, x: 36, y: 304); record("PersonalShields.png", "prosthetic_forearm", 36, 304, 24, 56)
blit(pProstHand,    into: &personalAtlas, x: 64, y: 304); record("PersonalShields.png", "prosthetic_hand", 64, 304, 24, 24)
blit(pProstGlow,    into: &personalAtlas, x: 92, y: 304); record("PersonalShields.png", "prosthetic_emissive", 92, 304, 24, 56)

let pDataWorld = trimAndFit(sDataDrive, targetW: 112, targetH: 48, pad: 2)
blit(pDataWorld, into: &personalAtlas, x: 0, y: 400); record("PersonalShields.png", "aegis_data_blueprint_world", 0, 400, 112, 48)

// Right half (x >= 512): Dedicated RIGHT-facing side-profile wearable sprites
// Vanguard side-profile armor: 114x174 opaque centered inside 128x180 (matches DLC bodyarmordescendant 110x173)
var pVangSideCell = RGBAImage(width: 128, height: 180)
let pVangSideFit = trimAndFit(sVanguardSide, targetW: 114, targetH: 174, pad: 0)
blit(pVangSideFit, into: &pVangSideCell, x: (128 - 114) / 2, y: (180 - 174) / 2)
let pVangSideGlow = makeEmissiveGlow(pVangSideCell, accentHex: Palette.violet)
blit(pVangSideCell, into: &personalAtlas, x: 512, y: 0);   record("PersonalShields.png", "vanguard_side_intact",   512, 0,   128, 180)
blit(pVangSideGlow, into: &personalAtlas, x: 512, y: 256); record("PersonalShields.png", "vanguard_side_emissive", 512, 256, 128, 180)

// Helios side-profile hip-wrap belt: snug 68x24 max opaque centered at (22, 16) inside 112x56
// (22px side margins -> 34 world px at 0.5 limb scale, hugging vanilla uniforms/suits cleanly without floating overhang)
var pHeliosSideCell = RGBAImage(width: 112, height: 56)
let pHeliosSideFit = trimAndFit(sHeliosSide, targetW: 68, targetH: 24, pad: 0)
blit(pHeliosSideFit, into: &pHeliosSideCell, x: (112 - 68) / 2, y: (56 - 24) / 2)
let pHeliosSideGlow = makeEmissiveGlow(pHeliosSideCell, accentHex: Palette.cyan)
blit(pHeliosSideCell, into: &personalAtlas, x: 640, y: 0);  record("PersonalShields.png", "helios_belt_side_intact",   640, 0,  112, 56)
blit(pHeliosSideGlow, into: &personalAtlas, x: 640, y: 64); record("PersonalShields.png", "helios_belt_side_emissive", 640, 64, 112, 56)

// Far right block (x=768..1016): SwappableProsthetic Arm Weapons (Hardlight Energy Blade Arm & Anti-Alien Arc Disruptor Arm)
// Row A (y=0..124): Hardlight Energy Blade Arm (aegis_blade_arm + blade_arm_retracted + aegis_energy_blade)
// Pure neutral-white emissive masks allow dynamic per-fuel-rod tinting (green/orange/silver/crimson) with zero cyan bleed.
let pBladeWorld   = trimAndFit(sBladeArm, targetW: 32, targetH: 88, pad: 1)
let pBladeForearm = trimAndFit(cropFraction(sBladeArm, yStart: 0.0, yEnd: 0.72), targetW: 24, targetH: 56, pad: 1)
let pBladeHand    = trimAndFit(cropFraction(sBladeArm, yStart: 0.70, yEnd: 1.0), targetW: 24, targetH: 24, pad: 1)
let pBladeGlow    = makeNeutralWhiteEmissive(pBladeForearm, accentHex: Palette.cyan)
let pBladeRetract = trimAndFit(sBladeRetract, targetW: 24, targetH: 56, pad: 1)
let pBladeFitted  = trimAndFit(sEnergyBlade, targetW: 112, targetH: 28, pad: 1)
let (pBladeWeaponRaw, pBladeWepGlow) = splitBladeHiltAndWhitePlasma(pBladeFitted)
let pBladeWeapon  = applyDescendantsNormalization(pBladeWeaponRaw, seed: 511)
blit(pBladeWorld,   into: &personalAtlas, x: 768, y: 0);  record("PersonalShields.png", "blade_arm_world",       768, 0,  32,  88)
blit(pBladeForearm, into: &personalAtlas, x: 804, y: 0);  record("PersonalShields.png", "blade_arm_forearm",     804, 0,  24,  56)
blit(pBladeHand,    into: &personalAtlas, x: 832, y: 0);  record("PersonalShields.png", "blade_arm_hand",        832, 0,  24,  24)
blit(pBladeGlow,    into: &personalAtlas, x: 860, y: 0);  record("PersonalShields.png", "blade_arm_emissive",    860, 0,  24,  56)
blit(pBladeRetract, into: &personalAtlas, x: 888, y: 0);  record("PersonalShields.png", "blade_arm_retracted",   888, 0,  24,  56)
blit(pBladeWeapon,  into: &personalAtlas, x: 768, y: 96); record("PersonalShields.png", "blade_weapon_extended", 768, 96, 112, 28)
blit(pBladeWepGlow, into: &personalAtlas, x: 888, y: 96); record("PersonalShields.png", "blade_weapon_emissive", 888, 96, 112, 28)

// Row B (y=192..324): Anti-Alien Arc/EMP Disruptor Arm (aegis_arc_arm + arc_arm_retracted + aegis_arc_emitter)
let pArcWorld   = trimAndFit(sArcArm, targetW: 36, targetH: 88, pad: 1)
let pArcForearm = trimAndFit(cropFraction(sArcArm, yStart: 0.0, yEnd: 0.72), targetW: 28, targetH: 56, pad: 1)
let pArcHand    = trimAndFit(cropFraction(sArcArm, yStart: 0.70, yEnd: 1.0), targetW: 24, targetH: 24, pad: 1)
let pArcGlow    = makeNeutralWhiteEmissive(pArcForearm, accentHex: Palette.violet)
let pArcRetract = trimAndFit(sArcRetract, targetW: 28, targetH: 56, pad: 1)
let pArcFitted  = trimAndFit(sArcEmitter, targetW: 120, targetH: 36, pad: 1)
let (pArcWeaponRaw, pArcWepGlow) = splitArcHousingAndWhiteGlow(pArcFitted)
let pArcWeapon  = applyDescendantsNormalization(pArcWeaponRaw, seed: 519)
blit(pArcWorld,   into: &personalAtlas, x: 768, y: 192); record("PersonalShields.png", "arc_arm_world",       768, 192, 36,  88)
blit(pArcForearm, into: &personalAtlas, x: 808, y: 192); record("PersonalShields.png", "arc_arm_forearm",     808, 192, 28,  56)
blit(pArcHand,    into: &personalAtlas, x: 840, y: 192); record("PersonalShields.png", "arc_arm_hand",        840, 192, 24,  24)
blit(pArcGlow,    into: &personalAtlas, x: 868, y: 192); record("PersonalShields.png", "arc_arm_emissive",    868, 192, 28,  56)
blit(pArcRetract, into: &personalAtlas, x: 900, y: 192); record("PersonalShields.png", "arc_arm_retracted",   900, 192, 28,  56)
blit(pArcWeapon,  into: &personalAtlas, x: 768, y: 288); record("PersonalShields.png", "arc_weapon_extended", 768, 288, 120, 36)
blit(pArcWepGlow, into: &personalAtlas, x: 896, y: 288); record("PersonalShields.png", "arc_weapon_emissive", 896, 288, 120, 36)

personalAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("PersonalShields.png"))

// -----------------------------------------------------------------------------
// 2. SubShieldDevices.png (1024x1024)
// -----------------------------------------------------------------------------
var devAtlas = RGBAImage(width: 1024, height: 1024)

func pack4States(_ raw: RGBAImage, prefix: String, w: Int, h: Int, x0: Int, y0: Int, accent: UInt32, seed: UInt32, alignBottom: Bool = true) {
    let intact  = trimAndFit(raw, targetW: w, targetH: h, pad: 2, alignBottom: alignBottom)
    let damaged = makeDamagedVariant(intact, severe: false, seed: seed)
    let broken  = makeDamagedVariant(intact, severe: true, seed: seed + 13)
    let glow    = makeEmissiveGlow(intact, accentHex: accent)
    blit(intact,  into: &devAtlas, x: x0,         y: y0); record("SubShieldDevices.png", "\(prefix)_intact",   x0,         y0, w, h)
    blit(damaged, into: &devAtlas, x: x0 + w,     y: y0); record("SubShieldDevices.png", "\(prefix)_damaged",  x0 + w,     y0, w, h)
    blit(broken,  into: &devAtlas, x: x0 + w * 2, y: y0); record("SubShieldDevices.png", "\(prefix)_broken",   x0 + w * 2, y0, w, h)
    blit(glow,    into: &devAtlas, x: x0 + w * 3, y: y0); record("SubShieldDevices.png", "\(prefix)_emissive", x0 + w * 3, y0, w, h)
}

pack4States(sCore360,    prefix: "subshield_core_360",   w: 256, h: 256, x0: 0,   y0: 0,   accent: Palette.cyan,    seed: 301)
pack4States(sPhaseEmp,   prefix: "subshield_phase_emp",  w: 256, h: 256, x0: 0,   y0: 256, accent: Palette.violet,  seed: 302)
pack4States(sCapacitor,  prefix: "subshield_capacitor",  w: 128, h: 160, x0: 0,   y0: 512, accent: Palette.cyan,    seed: 303)
// Hardlight Breach-Seal Projector: unlit smoked-glass base + pure neutral-white emissive lens
// for dynamic Traffic-Light ON/OFF/Sealing/Fault color tinting (sBreachSeal stays iconic emerald for AegisIconsAtlas.png)
do {
    let fitted = trimAndFit(sBreachSeal, targetW: 128, targetH: 128, pad: 2, alignBottom: true)
    let (intact, whiteLens) = splitBreachSealHousingAndWhiteLens(fitted)
    let damaged = makeDamagedVariant(intact, severe: false, seed: 304)
    let broken  = makeDamagedVariant(intact, severe: true,  seed: 304 + 13)
    blit(intact,    into: &devAtlas, x: 512, y: 512); record("SubShieldDevices.png", "subshield_breachseal_intact",   512, 512, 128, 128)
    blit(damaged,   into: &devAtlas, x: 640, y: 512); record("SubShieldDevices.png", "subshield_breachseal_damaged",  640, 512, 128, 128)
    blit(broken,    into: &devAtlas, x: 768, y: 512); record("SubShieldDevices.png", "subshield_breachseal_broken",   768, 512, 128, 128)
    blit(whiteLens, into: &devAtlas, x: 896, y: 512); record("SubShieldDevices.png", "subshield_breachseal_emissive", 896, 512, 128, 128)
}
pack4States(sConsole,    prefix: "subshield_console",    w: 160, h: 128, x0: 0,   y0: 688, accent: Palette.cyan,    seed: 305)

// Row 4: Exterior Hull Retrofit Clamps (Intact + Emissive + Broken!)
let rSmIntact = trimAndFit(sRetroSmall, targetW: 256, targetH: 96, pad: 2, alignBottom: true)
let rSmGlow   = makeEmissiveGlow(rSmIntact, accentHex: Palette.cyan)
let rSmBroken = makeDamagedVariant(rSmIntact, severe: true, seed: 306)
blit(rSmIntact, into: &devAtlas, x: 0,   y: 832); record("SubShieldDevices.png", "subshield_retrofit_small_intact",   0,   832, 256, 96)
blit(rSmGlow,   into: &devAtlas, x: 256, y: 832); record("SubShieldDevices.png", "subshield_retrofit_small_emissive", 256, 832, 256, 96)
blit(rSmBroken, into: &devAtlas, x: 0,   y: 928); record("SubShieldDevices.png", "subshield_retrofit_small_broken",   0,   928, 256, 96)

let rLgIntact = trimAndFit(sRetroLarge, targetW: 320, targetH: 112, pad: 2, alignBottom: true)
let rLgGlow   = makeEmissiveGlow(rLgIntact, accentHex: Palette.cyan)
let rLgBroken = makeDamagedVariant(rLgIntact, severe: true, seed: 307)
blit(rLgGlow,   into: &devAtlas, x: 640, y: 688); record("SubShieldDevices.png", "subshield_retrofit_large_emissive", 640, 688, 320, 112)
blit(rLgIntact, into: &devAtlas, x: 512, y: 800); record("SubShieldDevices.png", "subshield_retrofit_large_intact",   512, 800, 320, 112)
blit(rLgBroken, into: &devAtlas, x: 512, y: 912); record("SubShieldDevices.png", "subshield_retrofit_large_broken",   512, 912, 320, 112)

devAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("SubShieldDevices.png"))

// -----------------------------------------------------------------------------
// 3. SubShieldTurrets.png (1024x1024) — Dead rail/charge_bar sprites pruned; small_damaged added!
// -----------------------------------------------------------------------------
var turAtlas = RGBAImage(width: 1024, height: 1024)

// Small Bastion Turret
let tSmBase    = trimAndFit(sEmitSmBase,   targetW: 256, targetH: 256, pad: 4, alignBottom: true)
let tSmBaseDmg = makeDamagedVariant(tSmBase, severe: true, seed: 403)
let tSmBarrel  = trimAndFit(sEmitSmBarrel, targetW: 128, targetH: 256, pad: 2)
let tSmGlow    = makeEmissiveGlow(tSmBarrel, accentHex: Palette.cyan)
blit(tSmBase,    into: &turAtlas, x: 0,   y: 0); record("SubShieldTurrets.png", "emitter_small_base",     0,   0, 256, 256)
blit(tSmBarrel,  into: &turAtlas, x: 384, y: 0); record("SubShieldTurrets.png", "emitter_small_barrel",   384, 0, 128, 256)
blit(tSmGlow,    into: &turAtlas, x: 512, y: 0); record("SubShieldTurrets.png", "emitter_small_emissive", 512, 0, 128, 256)
blit(tSmBaseDmg, into: &turAtlas, x: 656, y: 0); record("SubShieldTurrets.png", "emitter_small_damaged",  656, 0, 256, 256)

// Heavy Bastion Turret
let tLgBase    = trimAndFit(sEmitLgBase,   targetW: 448, targetH: 384, pad: 4, alignBottom: true)
let tLgBarrel  = trimAndFit(sEmitLgBarrel, targetW: 256, targetH: 384, pad: 4)
let tLgGlow    = makeEmissiveGlow(tLgBarrel, accentHex: Palette.cyan)
let tLgBaseDmg = makeDamagedVariant(tLgBase, severe: true, seed: 404)
blit(tLgBase,    into: &turAtlas, x: 0,   y: 256); record("SubShieldTurrets.png", "emitter_large_base",     0,   256, 448, 384)
blit(tLgBarrel,  into: &turAtlas, x: 704, y: 256); record("SubShieldTurrets.png", "emitter_large_barrel",   704, 256, 256, 384)
blit(tLgGlow,    into: &turAtlas, x: 0,   y: 640); record("SubShieldTurrets.png", "emitter_large_emissive", 0,   640, 256, 384)
blit(tLgBaseDmg, into: &turAtlas, x: 256, y: 640); record("SubShieldTurrets.png", "emitter_large_damaged",  256, 640, 448, 384)

// Turret Attach-Point Bastion Shield Mount Collars (packed strictly in unused SubShieldTurrets.png regions)
// Small turret symmetric hull-mount collar (320x128, exact 4:1 downsample with right-to-left mirror symmetry)
let (tMountSmBaseRaw, tMountSmGlowRaw) = splitTurretAddonBaseAndWhiteEmissive(
    resizeExact(sTurretMountSmall, width: 320, height: 128)
)
let tMountSmBase = mirrorRightOntoLeft(tMountSmBaseRaw)
let tMountSmGlow = mirrorRightOntoLeft(tMountSmGlowRaw)
blit(tMountSmBase, into: &turAtlas, x: 704, y: 640); record("SubShieldTurrets.png", "turret_mount_small",          704, 640, 320, 128)
blit(tMountSmGlow, into: &turAtlas, x: 704, y: 768); record("SubShieldTurrets.png", "turret_mount_small_emissive", 704, 768, 320, 128)

// Large turret symmetric hull-mount collar: split on full 512x152 so centerline emissive bloom is seamless,
// then crop right half (x=256..511 -> 256x152) where x=0 is exact mirror centerline for FlipHorizontally left half.
let (tMountLgFullBase, tMountLgFullGlow) = splitTurretAddonBaseAndWhiteEmissive(
    resizeExact(sTurretMountLarge, width: 512, height: 152)
)
let tMountLgHalfBase = cropRect(tMountLgFullBase, x: 256, y: 0, w: 256, h: 152)
let tMountLgHalfGlow = cropRect(tMountLgFullGlow, x: 256, y: 0, w: 256, h: 152)
blit(tMountLgHalfBase, into: &turAtlas, x: 448, y: 256); record("SubShieldTurrets.png", "turret_mount_large_half",          448, 256, 256, 152)
blit(tMountLgHalfGlow, into: &turAtlas, x: 448, y: 408); record("SubShieldTurrets.png", "turret_mount_large_half_emissive", 448, 408, 256, 152)

// Physical Holdable Retrofit Module world sprites (bastion_turret_module_small & bastion_turret_module_large)
let tModSmWorld = trimAndFit(sTurretModSmall, targetW: 192, targetH: 80, pad: 2)
let tModLgWorld = trimAndFit(sTurretModLarge, targetW: 240, targetH: 112, pad: 2)
blit(tModSmWorld, into: &turAtlas, x: 448, y: 560); record("SubShieldTurrets.png", "bastion_turret_module_small",   448, 560, 192, 80)
blit(tModLgWorld, into: &turAtlas, x: 704, y: 904); record("SubShieldTurrets.png", "bastion_turret_module_large",   704, 904, 240, 112)

turAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("SubShieldTurrets.png"))

// -----------------------------------------------------------------------------
// 4. AegisIconsAtlas.png (512x512, 64x64 grid — Rows 0..3 hardware/DLC catalog slates; Rows 4..5 folded recipe blueprints)
// -----------------------------------------------------------------------------
var iconsAtlas = RGBAImage(width: 512, height: 512)

// Synced 64x64 diving suit bust icons in AegisIconsAtlas.png (primary 128x128 icons live in ShieldDivingSuits.png)
let combatBustEndFrac = 0.39
let abyssBustEndFrac  = 0.41
let combatIcon64 = makeDivingSuitBustIcon(sCombatStand, size: 64, bustEndFrac: combatBustEndFrac, padTop: 3, padBottom: 2, padSide: 1)
let abyssIcon64  = makeDivingSuitBustIcon(sAbyssStand,  size: 64, bustEndFrac: abyssBustEndFrac,  padTop: 3, padBottom: 2, padSide: 1)

// Composite turret preview icons & schematics: mount pedestal-free vertical barrel directly on base bearing
func composeTurretPreview(base: RGBAImage, barrel: RGBAImage, isLarge: Bool) -> RGBAImage {
    var comp = RGBAImage(width: 256, height: 256)
    let baseW = isLarge ? 236 : 210
    let baseH = isLarge ? 140 : 138
    let baseFit = trimAndFit(base, targetW: baseW, targetH: baseH, pad: 2, alignBottom: true)
    let baseX = (256 - baseW) / 2
    let baseY = 250 - baseH

    // Place barrel trunnion hub cleanly over the base's central gear bearing (base drawn in front, barrel behind like in-game!)
    let bW = isLarge ? 108 : 88
    let bH = isLarge ? 206 : 186
    let barrelFit = trimAndFit(barrel, targetW: bW, targetH: bH, pad: 2)
    let pivotInBaseY = baseY + Int(Double(baseH) * (isLarge ? 0.56 : 0.62))
    let pivotInBarrelY = Int(Double(bH) * (isLarge ? 0.90 : 0.88))
    let barrelY = max(4, pivotInBaseY - pivotInBarrelY)
    let barrelX = (256 - bW) / 2

    blit(barrelFit, into: &comp, x: barrelX, y: barrelY)
    blit(baseFit,   into: &comp, x: baseX,   y: baseY)
    return comp
}
let sEmitSmPreview = composeTurretPreview(base: sEmitSmBase, barrel: sEmitSmBarrel, isLarge: false)
let sEmitLgPreview = composeTurretPreview(base: sEmitLgBase, barrel: sEmitLgBarrel, isLarge: true)

// Dual-item bundle silhouette for blueprint_recipe_hull_defense (Breach-Seal + Small Retrofit)
let sHullDefenseBundle: RGBAImage = {
    var bundle = RGBAImage(width: 128, height: 128)
    let sealMini  = trimAndFit(sBreachSeal, targetW: 68, targetH: 68, pad: 2)
    let retroMini = trimAndFit(sRetroSmall, targetW: 108, targetH: 52, pad: 2)
    blit(sealMini,  into: &bundle, x: 8,  y: 4)
    blit(retroMini, into: &bundle, x: 14, y: 68)
    return bundle
}()

let iconSpecs: [(Int, Int, String, RGBAImage, UInt32, IconCardStyle, CGFloat)] = [
    // Row 0 (Personal + Loader — slender shields/prosthetics/belt angled diagonally like vanilla InventoryIconAtlas2!)
    (0, 0, "aegis_directional_shield",   sAegisDir,      Palette.cyan,    .none, -42.0),
    (1, 0, "helios_personal_shield",     sHelios,        Palette.cyan,    .none, -35.0),
    (2, 0, "sanctuary_dome_projector",   sSanctuary,     Palette.emerald, .none,   0.0),
    (3, 0, "vanguard_phase_harness",     sVanguard,      Palette.violet,  .none,   0.0),
    (4, 0, "aegis_prosthetic_arm",       sProsthetic,    Palette.cyan,    .none, -42.0),
    (5, 0, "subshield_capacitor_loader", sCapLoader,     Palette.cyan,    .none,   0.0),
    (6, 0, "aegis_blade_arm",            sBladeArm,      Palette.cyan,    .none, -42.0),
    (7, 0, "aegis_arc_arm",              sArcArm,        Palette.violet,  .none, -42.0),
    // Row 1 (Submarine / Devices)
    (0, 1, "subshield_core_360",         sCore360,       Palette.cyan,    .none,   0.0),
    (1, 1, "subshield_emitter_small",    sEmitSmPreview, Palette.cyan,    .none,   0.0),
    (2, 1, "subshield_emitter_large",    sEmitLgPreview, Palette.cyan,    .none,   0.0),
    (3, 1, "subshield_breachseal",       sBreachSeal,    Palette.emerald, .none,   0.0),
    (4, 1, "subshield_phase_emp",        sPhaseEmp,      Palette.violet,  .none,   0.0),
    (5, 1, "subshield_capacitor",        sCapacitor,     Palette.cyan,    .none,   0.0),
    (6, 1, "subshield_console",          sConsole,       Palette.cyan,    .none,   0.0),
    (7, 1, "subshield_retrofit_small",   sRetroSmall,    Palette.cyan,    .none,   0.0),
    // Row 2 (Retrofit Heavy + Descendants Catalog Data-Slates + Master Archive Drive)
    (0, 2, "subshield_retrofit_large",           sRetroLarge, Palette.cyan,    .none,           0.0),
    (1, 2, "blueprint_subshield_core_360",       sCore360,    Palette.cyan,    .catalogSlate,   0.0),
    (2, 2, "blueprint_subshield_breachseal",     sBreachSeal, Palette.emerald, .catalogSlate,   0.0),
    (3, 2, "blueprint_subshield_phase_emp",      sPhaseEmp,   Palette.violet,  .catalogSlate,   0.0),
    (4, 2, "blueprint_subshield_capacitor",      sCapacitor,  Palette.cyan,    .catalogSlate,   0.0),
    (5, 2, "blueprint_subshield_console",        sConsole,    Palette.cyan,    .catalogSlate,   0.0),
    (6, 2, "blueprint_sanctuary_dome_projector", sSanctuary,  Palette.emerald, .catalogSlate,   0.0),
    (7, 2, "aegis_data_blueprint",               sDataDrive,  Palette.cyan,    .none,           0.0),
    // Row 3 (Deployed Prosthetic Weapon Hotbar Icons + Bastion Turret Shield Retrofit Modules)
    (0, 3, "aegis_energy_blade",                 sEnergyBlade,    Palette.cyan,   .none, -42.0),
    (1, 3, "aegis_arc_emitter",                  sArcEmitter,     Palette.violet, .none, -42.0),
    (4, 3, "bastion_turret_module_small",        sTurretModSmall, Palette.cyan,   .none,   0.0),
    (5, 3, "bastion_turret_module_large",        sTurretModLarge, Palette.cyan,   .none,   0.0),
    // Row 4 (Outpost-Buyable Fabrication Recipe Blueprints — Barotrauma Folded Cobalt-Indigo Sheet)
    (0, 4, "blueprint_recipe_directional_shield", sAegisDir,    Palette.recipeGold, .recipeBlueprint, -42.0),
    (1, 4, "blueprint_recipe_helios_belt",        sHelios,      Palette.recipeGold, .recipeBlueprint, -35.0),
    (2, 4, "blueprint_recipe_sanctuary_dome",     sSanctuary,   Palette.recipeGold, .recipeBlueprint,   0.0),
    (3, 4, "blueprint_recipe_blade_arm",          sEnergyBlade, Palette.recipeGold, .recipeBlueprint, -42.0),
    (4, 4, "blueprint_recipe_prosthetic_arm",     sProsthetic,  Palette.recipeGold, .recipeBlueprint, -42.0),
    (5, 4, "blueprint_recipe_arc_arm",            sArcEmitter,  Palette.recipeGold, .recipeBlueprint, -42.0),
    (6, 4, "blueprint_recipe_vanguard_harness",   sVanguard,    Palette.recipeGold, .recipeBlueprint,   0.0),
    (7, 4, "blueprint_recipe_combat_divingsuit",  combatIcon64, Palette.recipeGold, .recipeBlueprint,   0.0),
    // Row 5 (Outpost-Buyable Fabrication Recipe Blueprints cont.)
    (0, 5, "blueprint_recipe_abyss_divingsuit",   abyssIcon64,        Palette.recipeGold, .recipeBlueprint, 0.0),
    (1, 5, "blueprint_recipe_hull_defense",       sHullDefenseBundle, Palette.recipeGold, .recipeBlueprint, 0.0),
    (2, 5, "blueprint_recipe_subshield_core",     sCore360,           Palette.recipeGold, .recipeBlueprint, 0.0),
    (3, 5, "blueprint_recipe_retrofit_large",     sRetroLarge,        Palette.recipeGold, .recipeBlueprint, 0.0),
    (4, 5, "blueprint_recipe_heavy_core",         sPhaseEmp,          Palette.recipeGold, .recipeBlueprint, 0.0),
]

for (col, row, key, img, accent, style, rotDeg) in iconSpecs {
    let icon = makeInventoryIcon(img, accentHex: accent, cardStyle: style, rotateDegrees: rotDeg)
    blit(icon, into: &iconsAtlas, x: col * 64, y: row * 64)
    record("AegisIconsAtlas.png", key, col * 64, row * 64, 64, 64)
}

blit(combatIcon64, into: &iconsAtlas, x: 2 * 64, y: 3 * 64)
record("AegisIconsAtlas.png", "aegis_combat_divingsuit", 2 * 64, 3 * 64, 64, 64)
blit(abyssIcon64,  into: &iconsAtlas, x: 3 * 64, y: 3 * 64)
record("AegisIconsAtlas.png", "aegis_abyss_divingsuit",  3 * 64, 3 * 64, 64, 64)
iconsAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("AegisIconsAtlas.png"))

// -----------------------------------------------------------------------------
// 5. AegisSchematics.png (1024x1024, 6x 256x389 Descendants dark inverted X-ray technical elevations)
// -----------------------------------------------------------------------------
var schemAtlas = RGBAImage(width: 1024, height: 1024)
blit(makeSchematicCard(from: sEmitSmPreview, isDirectional: true,  seed: 801), into: &schemAtlas, x: 0,   y: 0);   record("AegisSchematics.png", "schematic_emitter_small",  0,   0,   256, 389)
blit(makeSchematicCard(from: sEmitLgPreview, isDirectional: true,  seed: 802), into: &schemAtlas, x: 256, y: 0);   record("AegisSchematics.png", "schematic_emitter_large",  256, 0,   256, 389)
blit(makeSchematicCard(from: sCore360,       isDirectional: false, seed: 803), into: &schemAtlas, x: 512, y: 0);   record("AegisSchematics.png", "schematic_core_360",       512, 0,   256, 389)
blit(makeSchematicCard(from: sPhaseEmp,      isDirectional: false, seed: 804), into: &schemAtlas, x: 768, y: 0);   record("AegisSchematics.png", "schematic_phase_emp",      768, 0,   256, 389)
blit(makeSchematicCard(from: sRetroSmall,    isDirectional: true,  seed: 805), into: &schemAtlas, x: 0,   y: 389); record("AegisSchematics.png", "schematic_retrofit_small", 0,   389, 256, 389)
blit(makeSchematicCard(from: sRetroLarge,    isDirectional: true,  seed: 806), into: &schemAtlas, x: 256, y: 389); record("AegisSchematics.png", "schematic_retrofit_large", 256, 389, 256, 389)
schemAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("AegisSchematics.png"))

// -----------------------------------------------------------------------------
// 6. AegisUIAtlas.png (512x512 — 14 bespoke art_raw/ui/*.png + 2 procedural VFX; dead cells pruned)
// -----------------------------------------------------------------------------
let uiAtlas = generateUIAtlas(artRawDir: artRawDir)
uiAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("AegisUIAtlas.png"))
record("AegisUIAtlas.png", "affliction_energyshield_active",        0,   0,   128, 128)
record("AegisUIAtlas.png", "affliction_energyshield_emp_disrupted", 128, 0,   128, 128)
record("AegisUIAtlas.png", "minimap_shield_360",                    256, 0,   128, 128)
record("AegisUIAtlas.png", "minimap_shield_directional",            384, 0,   128, 128)
record("AegisUIAtlas.png", "upgrade_preview_emitter_small",         0,   128, 128, 80)
record("AegisUIAtlas.png", "upgrade_preview_emitter_large",         128, 128, 128, 80)
record("AegisUIAtlas.png", "upgrade_preview_core",                  256, 128, 128, 80)
record("AegisUIAtlas.png", "affliction_energyshield_anchored",      384, 128, 128, 128)
record("AegisUIAtlas.png", "fx_hit_ripple",                         0,   256, 128, 128)
record("AegisUIAtlas.png", "fx_glow_flare",                         128, 256, 128, 128)
record("AegisUIAtlas.png", "upgrade_aegis_shield_capacity",         256, 256, 128, 128)
record("AegisUIAtlas.png", "upgrade_aegis_shield_recharge",         384, 256, 128, 128)
record("AegisUIAtlas.png", "upgrade_aegis_shield_efficiency",       0,   384, 128, 128)
record("AegisUIAtlas.png", "upgrade_aegis_shield_reboot",           128, 384, 128, 128)
record("AegisUIAtlas.png", "upgrade_aegis_shield_hardening",        256, 384, 128, 128)
record("AegisUIAtlas.png", "upgrade_aegis_capacitor_overhaul",      384, 384, 128, 128)

// -----------------------------------------------------------------------------
// 7. hex_grid.png (256x256 seamless tileable)
// -----------------------------------------------------------------------------
let hexGrid = generateHexGrid()
hexGrid.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("hex_grid.png"))
record("hex_grid.png", "hex_grid_tile", 0, 0, 256, 256)

// -----------------------------------------------------------------------------
// 7b. hardlight_field.png (256x256 seamless painterly plasma + weathered hex)
// -----------------------------------------------------------------------------
let hardlightField = generateHardlightField()
hardlightField.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("hardlight_field.png"))
record("hardlight_field.png", "hardlight_field_tile", 0, 0, 256, 256)

// -----------------------------------------------------------------------------
// 8 & 9. Full-Body 512x256 Barotrauma-Native Limb Spritesheets
//        (AegisCombatSuitLimbs.png & AegisAbyssSuitLimbs.png)
//        Exact HumanDefaultRagdoll.xml 14-limb layout + full vanilla proportions + rounded dark joint caps
// -----------------------------------------------------------------------------
struct LimbBox {
    let lx: Int, ly: Int, lw: Int, lh: Int
}

struct SuitLimbLayout {
    let thigh:   LimbBox
    let leg:     LimbBox
    let torso:   LimbBox
    let waist:   LimbBox
    let arm:     LimbBox
    let forearm: LimbBox
    let hand:    LimbBox
    let foot:    LimbBox
}

// Tuned to exact vanilla HumanDefaultRagdoll.xml opaque proportions (shin ~102-110px, torso ~130-142px,
// forearm ~56-60px, hand y >= 2 top padding, solid closed rounded waist cup).
let combatLimbLayout = SuitLimbLayout(
    thigh:   LimbBox(lx: 10, ly: 8,  lw: 60, lh: 112),
    leg:     LimbBox(lx: 15, ly: 8,  lw: 50, lh: 112),
    torso:   LimbBox(lx: 12, ly: 18, lw: 88, lh: 146),
    waist:   LimbBox(lx: 20, ly: 4,  lw: 72, lh: 56),
    arm:     LimbBox(lx: 8,  ly: 4,  lw: 48, lh: 88),
    forearm: LimbBox(lx: 14, ly: 2,  lw: 36, lh: 60),
    hand:    LimbBox(lx: 18, ly: 3,  lw: 28, lh: 42),
    foot:    LimbBox(lx: 4,  ly: 2,  lw: 56, lh: 44)
)

let abyssLimbLayout = SuitLimbLayout(
    thigh:   LimbBox(lx: 10, ly: 8,  lw: 60, lh: 112),
    leg:     LimbBox(lx: 15, ly: 8,  lw: 50, lh: 112),
    torso:   LimbBox(lx: 12, ly: 18, lw: 88, lh: 146),
    waist:   LimbBox(lx: 20, ly: 4,  lw: 72, lh: 56),
    arm:     LimbBox(lx: 8,  ly: 4,  lw: 48, lh: 88),
    forearm: LimbBox(lx: 14, ly: 2,  lw: 36, lh: 60),
    hand:    LimbBox(lx: 18, ly: 3,  lw: 28, lh: 42),
    foot:    LimbBox(lx: 4,  ly: 2,  lw: 56, lh: 44)
)

func packDivingSuitLimbSheet(
    atlasName: String,
    torsoSide: RGBAImage,
    waistSide: RGBAImage,
    legSide: RGBAImage,
    armSide: RGBAImage,
    layout: SuitLimbLayout
) -> RGBAImage {
    var sheet = RGBAImage(width: 512, height: 256)
    let farShade = 0.88

    func placeLimb(_ src: RGBAImage, name: String, cx: Int, cy: Int, cw: Int, ch: Int, box: LimbBox, shaded: Bool = false) -> RGBAImage {
        let fitted = trimAndFit(src, targetW: box.lw, targetH: box.lh, pad: 0)
        let finalImg = shaded ? scaleRGB(fitted, factor: farShade) : fitted
        var cell = RGBAImage(width: cw, height: ch)
        blit(finalImg, into: &cell, x: box.lx, y: box.ly)
        blit(cell, into: &sheet, x: cx, y: cy)
        record(atlasName, name, cx, cy, cw, ch)
        return cell
    }

    // Verified landmarks from vertical straight-axis suit limbs (#40) + smooth rounded dark joint overlap caps
    let thighSrc   = applyRoundedJointCaps(cropFraction(legSide, yStart: 0.00, yEnd: 0.48), roundTop: false, roundBottom: true,  capFrac: 0.13)
    let legSrc     = applyRoundedJointCaps(cropFraction(legSide, yStart: 0.44, yEnd: 0.85), roundTop: true,  roundBottom: true,  capFrac: 0.12)
    let footSrc    = applyRoundedJointCaps(cropFraction(legSide, yStart: 0.81, yEnd: 1.00), roundTop: true,  roundBottom: false, capFrac: 0.16)
    let armSrc     = applyRoundedJointCaps(cropFraction(armSide, yStart: 0.00, yEnd: 0.48), roundTop: false, roundBottom: true,  capFrac: 0.13)
    let forearmSrc = applyRoundedJointCaps(cropFraction(armSide, yStart: 0.44, yEnd: 0.77), roundTop: true,  roundBottom: true,  capFrac: 0.13)
    let handSrc    = applyRoundedJointCaps(cropFraction(armSide, yStart: 0.73, yEnd: 1.00), roundTop: true,  roundBottom: false, capFrac: 0.14)

    _ = placeLimb(thighSrc,   name: "RightThigh",   cx: 0,   cy: 0,   cw: 80,  ch: 128, box: layout.thigh)
    _ = placeLimb(thighSrc,   name: "LeftThigh",    cx: 80,  cy: 0,   cw: 80,  ch: 128, box: layout.thigh,   shaded: true)
    _ = placeLimb(legSrc,     name: "RightLeg",     cx: 0,   cy: 128, cw: 80,  ch: 128, box: layout.leg)
    _ = placeLimb(legSrc,     name: "LeftLeg",      cx: 80,  cy: 128, cw: 80,  ch: 128, box: layout.leg,     shaded: true)
    let torsoCell = placeLimb(torsoSide, name: "Torso", cx: 160, cy: 0, cw: 112, ch: 192, box: layout.torso)
    _ = placeLimb(waistSide,  name: "Waist",        cx: 160, cy: 192, cw: 112, ch: 64,  box: layout.waist)
    _ = placeLimb(armSrc,     name: "RightArm",     cx: 272, cy: 0,   cw: 64,  ch: 96,  box: layout.arm)
    _ = placeLimb(armSrc,     name: "LeftArm",      cx: 336, cy: 0,   cw: 64,  ch: 96,  box: layout.arm,     shaded: true)
    _ = placeLimb(forearmSrc, name: "RightForearm", cx: 272, cy: 96,  cw: 64,  ch: 64,  box: layout.forearm)
    _ = placeLimb(forearmSrc, name: "LeftForearm",  cx: 336, cy: 96,  cw: 64,  ch: 64,  box: layout.forearm, shaded: true)
    _ = placeLimb(handSrc,    name: "RightHand",    cx: 272, cy: 160, cw: 64,  ch: 48,  box: layout.hand)
    _ = placeLimb(handSrc,    name: "LeftHand",     cx: 336, cy: 160, cw: 64,  ch: 48,  box: layout.hand,    shaded: true)
    _ = placeLimb(footSrc,    name: "RightFoot",    cx: 272, cy: 208, cw: 64,  ch: 48,  box: layout.foot)
    _ = placeLimb(footSrc,    name: "LeftFoot",     cx: 336, cy: 208, cw: 64,  ch: 48,  box: layout.foot,    shaded: true)

    sheet.savePNGOrExit(to: (outDir as NSString).appendingPathComponent(atlasName))
    return torsoCell
}

let combatPackedTorsoCell = packDivingSuitLimbSheet(
    atlasName: "AegisCombatSuitLimbs.png",
    torsoSide: sCombatTorso,
    waistSide: sCombatWaist,
    legSide: sCombatLeg,
    armSide: sCombatArm,
    layout: combatLimbLayout
)
let abyssPackedTorsoCell = packDivingSuitLimbSheet(
    atlasName: "AegisAbyssSuitLimbs.png",
    torsoSide: sAbyssTorso,
    waistSide: sAbyssWaist,
    legSide: sAbyssLeg,
    armSide: sAbyssArm,
    layout: abyssLimbLayout
)

// -----------------------------------------------------------------------------
// 10. ShieldDivingSuits.png (1024x512 — Row 0 Tier 1 Combat, Row 1 Tier 2 Abyssal; 4 dead torso rects pruned)
// -----------------------------------------------------------------------------
var suitAtlas = RGBAImage(width: 1024, height: 512)

func packDivingSuitRow(
    prefix: String,
    yBase: Int,
    helmet: RGBAImage,
    torsoSide: RGBAImage,
    waistSide: RGBAImage,
    armSide: RGBAImage,
    legSide: RGBAImage,
    standing: RGBAImage,
    worldFoldedRaw: RGBAImage,
    packedTorsoCell: RGBAImage,
    accentHex: UInt32,
    bustEndFrac: Double,
    bustDrawW: CGFloat,
    helmetTopY: CGFloat,
    armorGamma: Double,
    armorDarken: Double,
    topGlowHex: UInt32,
    midDarkHex: UInt32,
    botMistHex: UInt32,
    rimHex: UInt32,
    tintHex: UInt32,
    seed: UInt32
) {
    let helmFit  = trimAndFit(helmet, targetW: 112, targetH: 112, pad: 2)
    let helmGlow = makeEmissiveGlow(helmFit, accentHex: accentHex)

    // 1:1 112x192 torso emissive derived directly from the limb sheet's Torso cell (160,0,112,192)
    let torsoGlow1to1 = makeEmissiveGlow(packedTorsoCell, accentHex: accentHex)

    // Dedicated full folded suit sprite (helmet + torso + folded arms/legs/boots)
    let worldFold = trimAndFit(worldFoldedRaw, targetW: 160, targetH: 120, pad: 2, alignBottom: true)
    let lockerV   = composeVerticalLockerSuit(helmet: helmet, torsoSide: torsoSide, waistSide: waistSide, armSide: armSide, legSide: legSide)
    let lockerWin = composeLockerWindowSprite(
        standing: standing,
        bustDrawW: bustDrawW,
        helmetTopY: helmetTopY,
        armorGamma: armorGamma,
        armorDarken: armorDarken,
        topGlowHex: topGlowHex,
        midDarkHex: midDarkHex,
        botMistHex: botMistHex,
        rimHex: rimHex,
        tintHex: tintHex,
        seed: seed
    )
    let lockerH   = composeHorizontalLockerSuit(helmet: helmet, torsoSide: torsoSide, waistSide: waistSide, armSide: armSide, legSide: legSide)
    let bustIcon  = makeDivingSuitBustIcon(standing, size: 128, bustEndFrac: bustEndFrac, padTop: 5, padBottom: 4, padSide: 2)

    blit(helmFit,       into: &suitAtlas, x: 0,   y: yBase);       record("ShieldDivingSuits.png", "\(prefix)_helmet",              0,   yBase,       112, 112)
    blit(helmGlow,      into: &suitAtlas, x: 120, y: yBase);       record("ShieldDivingSuits.png", "\(prefix)_helmet_emissive",     120, yBase,       112, 112)
    blit(lockerH,       into: &suitAtlas, x: 0,   y: yBase + 184); record("ShieldDivingSuits.png", "\(prefix)_locker_h",            0,   yBase + 184, 224, 64)
    blit(worldFold,     into: &suitAtlas, x: 512, y: yBase);       record("ShieldDivingSuits.png", "\(prefix)_world",               512, yBase,       160, 120)
    blit(bustIcon,      into: &suitAtlas, x: 512, y: yBase + 128); record("ShieldDivingSuits.png", "\(prefix)_icon",                512, yBase + 128, 128, 128)
    blit(lockerV,       into: &suitAtlas, x: 680, y: yBase);       record("ShieldDivingSuits.png", "\(prefix)_locker_v",            680, yBase,       76,  192)
    blit(lockerWin,     into: &suitAtlas, x: 764, y: yBase);       record("ShieldDivingSuits.png", "\(prefix)_locker_win",          764, yBase,       80,  208)
    blit(torsoGlow1to1, into: &suitAtlas, x: 856, y: yBase);       record("ShieldDivingSuits.png", "\(prefix)_torso_emissive_1to1", 856, yBase,       112, 192)
}

// Desaturated frosted Barotrauma locker window palettes (mean sat <= 0.25, matching vanilla pucs.png / containers.png)
packDivingSuitRow(
    prefix: "combat_suit",
    yBase: 0,
    helmet: sCombatHelm,
    torsoSide: sCombatTorso,
    waistSide: sCombatWaist,
    armSide: sCombatArm,
    legSide: sCombatLeg,
    standing: sCombatStand,
    worldFoldedRaw: sCombatWorld,
    packedTorsoCell: combatPackedTorsoCell,
    accentHex: Palette.cyan,
    bustEndFrac: combatBustEndFrac,
    bustDrawW: 162.0,
    helmetTopY: 9.0,
    armorGamma: 1.06,
    armorDarken: 0.94,
    topGlowHex: 0x9AB9BE,
    midDarkHex: 0x263237,
    botMistHex: 0x627D84,
    rimHex: 0xD8E8EC,
    tintHex: 0x8CA6AC,
    seed: 701
)
packDivingSuitRow(
    prefix: "abyss_suit",
    yBase: 256,
    helmet: sAbyssHelm,
    torsoSide: sAbyssTorso,
    waistSide: sAbyssWaist,
    armSide: sAbyssArm,
    legSide: sAbyssLeg,
    standing: sAbyssStand,
    worldFoldedRaw: sAbyssWorld,
    packedTorsoCell: abyssPackedTorsoCell,
    accentHex: Palette.violet,
    bustEndFrac: abyssBustEndFrac,
    bustDrawW: 164.0,
    helmetTopY: 9.0,
    armorGamma: 0.98,
    armorDarken: 1.02,
    topGlowHex: 0xABA0B8,
    midDarkHex: 0x2B2534,
    botMistHex: 0x706380,
    rimHex: 0xE0DAE8,
    tintHex: 0x9C90AC,
    seed: 709
)
suitAtlas.savePNGOrExit(to: (outDir as NSString).appendingPathComponent("ShieldDivingSuits.png"))

// Write manifest JSON for automated verification (stored in art_raw/, never inside mod/)
do {
    let jsonData = try JSONSerialization.data(withJSONObject: manifest, options: [.prettyPrinted, .sortedKeys])
    try FileManager.default.createDirectory(atPath: artRawDir, withIntermediateDirectories: true)
    let manifestPath = (artRawDir as NSString).appendingPathComponent("sprite_manifest.json")
    try jsonData.write(to: URL(fileURLWithPath: manifestPath))
} catch {
    fputs("ERROR: Failed to write sprite_manifest.json: \(error)\n", stderr)
    exit(1)
}

print("DONE: Packed 11 atlases (raw ingested=\(rawCount), procedural fallback=\(fallbackCount)).")
