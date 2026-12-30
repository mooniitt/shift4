import Carbon
import Foundation

@MainActor
final class HotKeyManager {
    private var hotKeyRef: EventHotKeyRef?
    private var eventHandlerRef: EventHandlerRef?
    private let onTrigger: @MainActor () -> Void

    private(set) var isEnabled: Bool = false

    // 'SFT4' signature
    private let hotKeyID = EventHotKeyID(signature: 0x53465434, id: 1)

    init(onTrigger: @escaping @MainActor () -> Void) {
        self.onTrigger = onTrigger
        installEventHandler()
    }

    deinit {
        if let ref = hotKeyRef {
            UnregisterEventHotKey(ref)
        }
        if let handler = eventHandlerRef {
            RemoveEventHandler(handler)
        }
    }

    private func installEventHandler() {
        var eventType = EventTypeSpec(
            eventClass: OSType(kEventClassKeyboard),
            eventKind: UInt32(kEventHotKeyPressed)
        )

        let userData = Unmanaged.passUnretained(self).toOpaque()
        let callback: EventHandlerUPP = { _, event, userData -> OSStatus in
            guard let event, let userData else { return OSStatus(eventNotHandledErr) }

            var pressedID = EventHotKeyID()
            let status = GetEventParameter(
                event,
                EventParamName(kEventParamDirectObject),
                EventParamType(typeEventHotKeyID),
                nil,
                MemoryLayout<EventHotKeyID>.size,
                nil,
                &pressedID
            )

            guard status == noErr, pressedID.signature == 0x53465434, pressedID.id == 1 else {
                return OSStatus(eventNotHandledErr)
            }

            let manager = Unmanaged<HotKeyManager>.fromOpaque(userData).takeUnretainedValue()
            Task { @MainActor in
                manager.onTrigger()
            }
            return noErr
        }

        InstallEventHandler(
            GetApplicationEventTarget(),
            callback,
            1,
            &eventType,
            userData,
            &eventHandlerRef
        )
    }

    @discardableResult
    func register() -> Bool {
        guard !isEnabled else { return true }

        // Shift + 4 (kVK_ANSI_4 = 0x15)
        let status = RegisterEventHotKey(
            UInt32(kVK_ANSI_4),
            UInt32(shiftKey),
            hotKeyID,
            GetApplicationEventTarget(),
            0,
            &hotKeyRef
        )

        isEnabled = (status == noErr)
        return isEnabled
    }

    func unregister() {
        guard isEnabled, let ref = hotKeyRef else { return }
        UnregisterEventHotKey(ref)
        hotKeyRef = nil
        isEnabled = false
    }

    func toggle() -> Bool {
        if isEnabled {
            unregister()
        } else {
            register()
        }
        return isEnabled
    }
}
