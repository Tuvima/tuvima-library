import SwiftUI
import TuvimaCore
import UIKit

/// The one thing on the player that takes focus. The player draws its own focus ring from the contract's rules, so the
/// remote's presses and swipes come here and go to the core key map. A swipe on the Siri Remote's touch surface moves
/// focus like an arrow; Back is the Back (Menu) button.
struct TVRemoteInput: UIViewRepresentable {
    /// What VoiceOver reads: the focused control.
    let spoken: String
    let press: (TVKeyAction) -> Void

    func makeUIView(context: Context) -> TVRemoteView { TVRemoteView() }

    func updateUIView(_ view: TVRemoteView, context: Context) {
        view.press = press
        view.speak(spoken)
        view.takeFocus()
    }
}

final class TVRemoteView: UIView {
    var press: (TVKeyAction) -> Void = { _ in }
    private var held: Timer?
    private var spoken = ""

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .clear
        isAccessibilityElement = true
        for direction in [UISwipeGestureRecognizer.Direction.up, .down, .left, .right] {
            let swipe = UISwipeGestureRecognizer(target: self, action: #selector(swiped(_:)))
            swipe.direction = direction
            swipe.allowedTouchTypes = [NSNumber(value: UITouch.TouchType.indirect.rawValue)]
            addGestureRecognizer(swipe)
        }
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("Built in code only.") }

    override var canBecomeFocused: Bool { true }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        if window == nil {
            stopHolding()
        } else {
            takeFocus()
        }
    }

    /// Brings the remote to the player. A view that does not hold focus cannot ask for it itself, so the request goes
    /// through the window's root, where this is the only thing that can take focus (the pages underneath are disabled).
    /// While the rename box is up the request is ignored.
    func takeFocus() {
        // A turn later, once the pages underneath have given focus up.
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.isFocused, let root = self.window?.rootViewController,
                  root.presentedViewController == nil, let system = UIFocusSystem.focusSystem(for: self) else { return }
            system.requestFocusUpdate(to: root)
            system.updateFocusIfNeeded()
        }
    }

    func speak(_ text: String) {
        accessibilityLabel = text
        guard text != spoken else { return }
        spoken = text
        if UIAccessibility.isVoiceOverRunning { UIAccessibility.post(notification: .announcement, argument: text) }
    }

    @objc private func swiped(_ swipe: UISwipeGestureRecognizer) {
        switch swipe.direction {
        case .up: press(.up)
        case .down: press(.down)
        case .left: press(.left)
        case .right: press(.right)
        default: break
        }
    }

    private func action(_ type: UIPress.PressType) -> TVKeyAction? {
        switch type {
        case .upArrow: .up
        case .downArrow: .down
        case .leftArrow: .left
        case .rightArrow: .right
        case .select: .select
        case .menu: .back
        case .playPause: .playPause
        default: nil
        }
    }

    // A handled press is never passed on: an unhandled Back would leave the app.
    override func pressesBegan(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        var other = Set<UIPress>()
        for item in presses {
            guard let key = action(item.type) else {
                other.insert(item)
                continue
            }
            stopHolding()
            press(key)
            if key.repeats { hold(key) }
        }
        if !other.isEmpty { super.pressesBegan(other, with: event) }
    }

    override func pressesEnded(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        stopHolding()
        let other = presses.filter { action($0.type) == nil }
        if !other.isEmpty { super.pressesEnded(other, with: event) }
    }

    override func pressesCancelled(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        stopHolding()
        let other = presses.filter { action($0.type) == nil }
        if !other.isEmpty { super.pressesCancelled(other, with: event) }
    }

    /// A held arrow keeps moving.
    private func hold(_ key: TVKeyAction) {
        held = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.held = Timer.scheduledTimer(withTimeInterval: 0.15, repeats: true) { [weak self] _ in
                    MainActor.assumeIsolated { self?.press(key) }
                }
            }
        }
    }

    private func stopHolding() {
        held?.invalidate()
        held = nil
    }
}
