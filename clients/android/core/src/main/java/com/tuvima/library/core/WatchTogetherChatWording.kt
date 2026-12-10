package com.tuvima.library.core

/**
 * Every sentence Watch Together chat shows in the Android apps, in one place, worded as the Dashboard words them
 * (`WatchTogetherChatWording.cs`; watch-together spec v3 D15, v4 D31 to D33, v5 D36 to D38). The first-use card's own wording comes from the
 * Engine (D34), so every app and the Dashboard show the same text. "Library" is the app; "Tuvima" is only the company that runs chat. Nothing
 * here is built from a person's chat text. The five lines marked "new" have no Dashboard twin (the device sign-in code and "Chat on your
 * phone") and are awaiting the product owner's review.
 */
object WatchTogetherChatWording {
    /** The one line offered with the chat switch: what turning chat on means. */
    const val OFFER_LINE = "Chat in Watch Together rooms through Tuvima"

    /** The Chat button's name, and the heading until the room says the server's own name. */
    const val CHAT_LABEL = "Chat"

    const val UNREAD_LABEL = "New messages"
    const val CLOSE_LABEL = "Close chat"
    const val LAPSE_TITLE = "Chat is paused"
    const val LAPSE_BODY = "The plan that covers chat has ended. Watching together carries on as before."
    const val UNAVAILABLE = "Chat is unavailable"

    /** The one quiet line when the 6-hour chat pass ends mid-film (spec v5 D37). Shown only to a person signed in with Tuvima ID. */
    const val PASS_ENDED = "Sign in again to keep chatting"

    const val CONNECTING = "Joining the chat"
    const val TRY_AGAIN = "Try again"
    const val DISMISS_NOTE = "Close note"
    const val CHAT_SWITCH_LABEL = "Chat for this session"
    const val CHAT_OFF_NOTE = "Chat is off for this session."
    const val EMPTY = "No messages yet. Messages are not kept for people who join later."
    const val COMPOSER_LABEL = "Write a message"
    const val SEND_LABEL = "Send"
    const val MESSAGE_OPTIONS = "Message options"
    const val MUTE_LABEL = "Mute"
    const val UNMUTE_LABEL = "Unmute"
    const val BLOCK_LABEL = "Block"
    const val UNBLOCK_LABEL = "Unblock"
    const val REPORT_LABEL = "Report"
    const val CANCEL_LABEL = "Cancel"
    const val REPORT_TITLE = "Report this message"
    const val REPORT_NOTE_LABEL = "Add a note (optional)"
    const val REPORT_SEND = "Send report"
    const val REPORT_SENT = "Report sent."
    const val REMOVED = "You were removed from chat."
    const val CLOSED = "The chat room has closed."
    const val REACTIONS_LABEL = "Reactions"
    const val NOT_ALLOWED = "Chat is not open to you in this room."
    const val SERVER_OFF = "Chat is not switched on for this server right now."
    const val REPORT_LIMIT = "Too many reports for now. Try again later."

    /** New: where a television sends a person who wants to write (a television only reads and reacts; spec v3 D25). */
    const val CHAT_ON_PHONE = "Chat on your phone"

    /** New: the device sign-in (spec v5 D38). The code is approved at Tuvima ID, on any phone or computer. */
    const val SIGN_IN_LINE = "To chat, enter this code at"
    const val SIGN_IN_WAITING = "Waiting for you to approve the code"
    const val SIGN_IN_EXPIRED = "That code ran out."
    const val SIGN_IN_NEW_CODE = "Show a new code"

    /** The four reactions, in order: the Social code and the word on the button. */
    val REACTIONS: List<Pair<String, String>> = listOf("laugh" to "Laugh", "wow" to "Wow", "heart" to "Heart", "sad" to "Sad")

    /** The four report reasons, in order: the Social code and the plain sentence. */
    val REPORT_REASONS: List<Pair<String, String>> = listOf(
        "threat_of_violence" to "A threat of violence",
        "danger_to_someone" to "Someone may be in danger",
        "illegal_content" to "Illegal content",
        "child_safety" to "A child may not be safe",
    )

    /** Said after a person's name in the room's own list: "Maya is typing", "Maya joined", "Maya left", "Maya reacted: Laugh". */
    const val TYPING_SUFFIX = "is typing"
    const val JOINED_SUFFIX = "joined"
    const val LEFT_SUFFIX = "left"
    const val REACTED_PREFIX = "reacted:"

    fun reactionLabel(code: String?): String? = REACTIONS.firstOrNull { it.first == code }?.second

    fun roomsNote(rooms: Int) = "This server can have $rooms chat rooms open at once, and they are all in use."

    fun seatsNote(seats: Int) = "A chat room has $seats seats, and all of them are taken."

    fun charsNote(chars: Int) = "A message can be up to $chars characters."

    /** The quiet note for a refusal on the live connection (`unavailable` with a reason); the connection's own words, never an error code. */
    fun noteForUnavailable(reason: String?, caps: WatchTogetherChatCaps): String = when (reason) {
        "server_off" -> SERVER_OFF
        "full" -> seatsNote(caps.people)
        "not_allowed" -> NOT_ALLOWED
        else -> UNAVAILABLE
    }

    /**
     * The quiet note for a refused action (switch, seat); null when the screen says it another way. Chat is never shown to someone who is not
     * signed in with Tuvima ID, so no screen says anything about it (spec v5 D36): `chat_hidden` and `chat_not_in_plan` are null.
     */
    fun noteForRefusal(code: String?, caps: WatchTogetherChatCaps): String? = when (code) {
        WatchTogetherChatErrors.ROOM_LIMIT -> roomsNote(caps.rooms)
        WatchTogetherChatErrors.HIDDEN -> null
        WatchTogetherChatErrors.CHAT_OFF -> CHAT_OFF_NOTE
        WatchTogetherChatErrors.NOT_IN_PLAN -> null
        else -> UNAVAILABLE
    }

    /** The note for an error frame the room sent back; most are the person's own pace and say nothing. */
    fun noteForError(code: String?, caps: WatchTogetherChatCaps): String? = when (code) {
        "too_long" -> charsNote(caps.chars)
        "report_limit" -> REPORT_LIMIT
        else -> null
    }
}
