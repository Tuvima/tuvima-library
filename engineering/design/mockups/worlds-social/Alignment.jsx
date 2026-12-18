import React, { useState } from "react";

export function Alignment({ rev }) {
    const [enabled, enable] = useState(false);
    const [linked, link] = useState(false);
    const [speech, listen] = useState(false);
    const [count, vote] = useState(false);
    const [review, show] = useState(false);
    const [sent, submit] = useState(false);
    const [named, rename] = useState(false);
    const [checked, confirm] = useState(false);
    const [medium, select] = useState("Book");
    const [position, jump] = useState("Original position");
    const [edition, change] = useState("Matched");
    const active = enabled && linked;
    const matched = edition === "Matched";
    return (
        <div className="wstack">
            <h3>Home Library · Tuvima+</h3>
            <p>
                World sync needs a small local model. It checks existing
                credits, text and chapters first. Library sends public work
                identifiers and revision numbers for matching.
            </p>
            <label className="gap23">
                <input
                    type="checkbox"
                    checked={enabled}
                    onChange={(e) => {
                        enable(e.target.checked);
                        link(false);
                        show(false);
                    }}
                />
                Enable local World AI on this server
            </label>
            <label className="gap23">
                <input
                    type="checkbox"
                    checked={speech}
                    disabled={!enabled}
                    onChange={(e) => listen(e.target.checked)}
                />
                Use local Whisper for short gaps in speech timing
            </label>
            <label className="gap23">
                <input
                    type="checkbox"
                    checked={count}
                    disabled={!enabled}
                    onChange={(e) => vote(e.target.checked)}
                />
                Count matched titles toward community artwork demand
            </label>
            <small>
                Participation is optional. Audio, book text, transcripts and
                progress stay on this server.
            </small>
            <button
                className="btn btn-primary"
                disabled={!enabled}
                onClick={() => {
                    link(!linked);
                    show(false);
                }}
            >
                {active ? "Disconnect preview" : "Authorize preview server"}
            </button>
            <p role="status">
                {active
                    ? "Connected · Revision " +
                      rev +
                      " · Book and audiobook found"
                    : enabled
                      ? "Ready for authorization"
                      : "Sync off · Local records and manual imports remain available"}
            </p>
            {active && (
                <>
                    <hr />
                    <h2>Leviathan Wakes</h2>
                    <label>
                        Audiobook edition
                        <select
                            value={edition}
                            onChange={(e) => {
                                change(e.target.value);
                                select("Book");
                                jump("Original position");
                                show(false);
                            }}
                        >
                            <option value="Matched">
                                Jefferson Mays · 57 markers
                            </option>
                            <option value="Other">
                                Different recording · Unverified
                            </option>
                        </select>
                    </label>
                    {matched ? (
                        <>
                            <h3>Chapter labels</h3>
                            <p>
                                Track 001 is the prologue. Align the opening
                                chapters before applying names. Playback and
                                file tags keep their original track order.
                            </p>
                            {[
                                "Prologue · Julie",
                                "Chapter 1 · Holden",
                                "Chapter 2 · Miller",
                            ].map((name, i) => (
                                <div className="wrow" key={i}>
                                    <span>
                                        {"00" + (i + 1)}
                                        <small>Original marker</small>
                                    </span>
                                    <span>
                                        {name}
                                        <small>
                                            {named
                                                ? "Display override"
                                                : "Suggested from ebook"}
                                        </small>
                                    </span>
                                </div>
                            ))}
                            <button
                                className="btn btn-small"
                                onClick={() => rename(!named)}
                            >
                                {named
                                    ? "Restore numbered labels"
                                    : "Apply 3 display labels"}
                            </button>
                            <hr />
                            <h3>Switch between reading and listening</h3>
                            <p>
                                Preview · Book chapter 1, opening passage ↔
                                track 002, opening segment.{" "}
                                {speech
                                    ? "Whisper can compare a short local audio window."
                                    : "Use the chapter boundary and verify the opening by hand."}
                            </p>
                            <small>
                                Illustrative alignment only. A marker count
                                alone cannot verify a sentence. The saved
                                position is safe during preview.
                            </small>
                            <label className="gap23">
                                <input
                                    type="checkbox"
                                    checked={checked}
                                    onChange={(e) => {
                                        confirm(e.target.checked);
                                        jump("Original position");
                                        select("Book");
                                    }}
                                />
                                I confirmed the same passage in both editions
                            </label>
                            <p role="status">
                                {medium} · {position}
                            </p>
                            <div className="wbuttons">
                                <button
                                    className="btn btn-primary btn-small"
                                    disabled={!checked}
                                    onClick={() => {
                                        select(
                                            medium === "Book"
                                                ? "Audiobook"
                                                : "Book",
                                        );
                                        jump(
                                            medium === "Book"
                                                ? "Track 002 · Opening segment"
                                                : "Chapter 1 · Opening passage",
                                        );
                                    }}
                                >
                                    {medium === "Book"
                                        ? "Continue listening"
                                        : "Continue reading"}
                                </button>
                                <button
                                    className="btn btn-small"
                                    disabled={position === "Original position"}
                                    onClick={() => {
                                        jump("Original position");
                                        select("Book");
                                    }}
                                >
                                    Undo switch
                                </button>
                            </div>
                            <hr />
                            <h3>Share a finding</h3>
                            <p>
                                Help other editions with a reviewed chapter
                                suggestion. Your progress and exact location are
                                private.
                            </p>
                            <button
                                className="btn btn-small"
                                onClick={() => show(!review)}
                            >
                                {review
                                    ? "Close preview"
                                    : "Preview contribution"}
                            </button>
                            {review && (
                                <>
                                    <dl>
                                        <dt>Work</dt>
                                        <dd>Leviathan Wakes</dd>
                                        <dt>Edition</dt>
                                        <dd>
                                            Jefferson Mays · Example edition A
                                        </dd>
                                        <dt>Claim</dt>
                                        <dd>Chapter 1 · Holden · Marker 002</dd>
                                        <dt>Evidence</dt>
                                        <dd>
                                            Sample cleared chapter list ·
                                            Revision 1
                                        </dd>
                                        <dt>Assistance</dt>
                                        <dd>Local AI</dd>
                                    </dl>
                                    <small>
                                        Only an eligible reference can support
                                        this claim. The community may distribute
                                        approved text manually and through paid
                                        sync.
                                    </small>
                                    <button
                                        className="btn btn-small btn-primary"
                                        disabled={!checked || sent}
                                        onClick={() => submit(true)}
                                    >
                                        {sent
                                            ? "Queued for review · Simulation"
                                            : "Confirm sample submission"}
                                    </button>
                                </>
                            )}
                        </>
                    ) : (
                        <p>
                            Recording unverified. Keep original labels and
                            separate positions. Verify this recording
                            independently before linking it.
                        </p>
                    )}
                </>
            )}
        </div>
    );
}
