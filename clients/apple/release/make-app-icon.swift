// Draws the iPhone and iPad app icon from the brand mark: opaque, 1024 x 1024, the mark on the app's dark background.
// Run from the repository root:  swift clients/apple/release/make-app-icon.swift
import AppKit

let side = 1024
let source = "assets/images/tuvima-icon.svg"
let target = "clients/apple/iOS/Assets.xcassets/AppIcon.appiconset/icon-1024.png"

guard let mark = NSImage(contentsOfFile: source),
      let space = CGColorSpace(name: CGColorSpace.sRGB),
      let context = CGContext(
        data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: 0, space: space,
        // Apple refuses an app icon with transparency.
        bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)
else { fatalError("Run this from the repository root.") }

context.setFillColor(CGColor(srgbRed: 0x10 / 255.0, green: 0x11 / 255.0, blue: 0x15 / 255.0, alpha: 1))
context.fill(CGRect(x: 0, y: 0, width: side, height: side))
let width = CGFloat(side) * 0.66
let height = width * mark.size.height / mark.size.width
NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
mark.draw(in: NSRect(x: (CGFloat(side) - width) / 2, y: (CGFloat(side) - height) / 2, width: width, height: height))

guard let image = context.makeImage(),
      let data = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
else { fatalError("Could not write the picture.") }
try data.write(to: URL(fileURLWithPath: target))
print("Wrote \(target)")
