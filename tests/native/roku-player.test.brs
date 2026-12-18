' Off-device: brs -r tests/native clients/roku/components/PlayerLogic.brs tests/native/roku-player.test.brs | grep -Fx "Roku player logic passed"
sub Main()
    before = plTools("episode", { hasEpisodes: false, canBookmark: false })
    after = plTools("episode", { hasEpisodes: true, canBookmark: true })
    focus = plToolFocus(after, before[0].key)
    if focus.zone <> "tools" or focus.index <> 1 then print "FAIL: Audio & subtitles must keep focus" : return
    moved = plMoveFocus(focus.zone, focus.index, "right", [], after.Count(), false)
    if after[moved.index].key <> "bookmarks" then print "FAIL: Right must reach Bookmarks" : return
    focus = plToolFocus(before, "episodes")
    if focus.zone <> "transport" or focus.index <> 2 then print "FAIL: Missing tool must return to Play" : return
    focus = plToolFocus([], "audio-subtitles")
    if focus.zone <> "transport" or focus.index <> 2 then print "FAIL: Empty tools must return to Play" : return
    info = plInfoModel({ recommendedDelivery: "hls", technical: { audioCodec: "aac" } })
    if info.rows.Count() <> 1 or info.rows[0].title <> "Source audio" then print "FAIL: Do not assume conversion or connection" : return
    info = plInfoModel({ playbackPath: { rung: "repackage" } })
    if info.rows[0].second <> "Repackaged" then print "FAIL: Repackage is a distinct path" : return
    print "Roku player logic passed"
end sub
