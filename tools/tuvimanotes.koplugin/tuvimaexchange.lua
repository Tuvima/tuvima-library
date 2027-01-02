-- Only the open book participates. Never send the document path or sidecar.
local hash = require("ffi/sha2")
local colors = { yellow=true, red=true, green=true, blue=true, purple=true,
    orange=true, cyan=true, olive=true, gray=true }
local drawers = { lighten=true, underscore=true, strikeout=true, invert=true }

local function key(item)
    return hash.md5(item.datetime .. "|" .. item.pos0)
end

local function mark(item)
    return { datetime=item.datetime, posFormat="xpointer", pos0=item.pos0, pos1=item.pos1,
        text=item.text, note=item.note, color=item.color or "yellow", drawer=item.drawer }
end

local function digest(item)
    return hash.sha256(table.concat({ item.pos1, item.text, item.note or "", item.color or "yellow" }, "\0"))
end

local function supported(item)
    return drawers[item.drawer] and colors[item.color or "yellow"] and not item.text_edited
        and type(item.pos1) == "string" and #item.pos0 <= 1500 and #item.pos1 <= 1500
        and type(item.text) == "string" and #item.text > 0 and #item.text <= 4000
        and (not item.note or (type(item.note) == "string" and #item.note <= 4000))
end

local function prepare(ui, document, previous, deletes)
    local live, known, changes, pending, removed = {}, {}, {}, {}, {}
    local skipped, deferred = 0, 0
    for _, item in ipairs(ui.annotation.annotations) do
        if item.drawer then
            assert(type(item.pos0) == "string" and type(item.datetime) == "string")
            local id = key(item)
            assert(not live[id], "ambiguous annotation")
            live[id] = item
            known[#known+1] = { k=id }
            if not supported(item) then
                skipped = skipped + 1
            elseif previous[id] ~= digest(item) then
                if #changes < 50 then
                    changes[#changes+1] = mark(item)
                    pending[id] = digest(item)
                else
                    deferred = deferred + 1
                end
            end
        end
    end
    -- A partial batch must not apply an older remote edit over an unsent local one.
    local complete = skipped == 0 and deferred == 0
    if deletes and complete then
        for id in pairs(previous) do
            if not live[id] then removed[#removed+1] = id end
        end
    end
    local book = { hash=document, keys=known, changes=changes,
        keysComplete=complete, removedKeys=removed }

    local function apply(result)
        assert(result.hash == document)
        local delta = result.toApply
        local ack = { hash=document, applied={}, deleted={} }
        local saved = {}
        for id, value in pairs(previous) do
            if live[id] or not complete then saved[id] = value end
        end
        for id, value in pairs(pending) do saved[id] = value end
        local seen = {}
        local function receive(row, adding)
            local item = live[row.key]
            if seen[row.key] or adding ~= (item == nil) or row.posFormat ~= "xpointer"
                or not row.pos0 or not row.pos1 or key(row) ~= row.key
                or (item and (saved[row.key] ~= digest(item) or item.text ~= row.text
                    or item.pos1 ~= row.pos1 or not supported(item)))
                or not ui.annotation:isTextAtXPointers(row.text, row.pos0, row.pos1) then
                skipped = skipped + 1
                return
            end
            seen[row.key] = true
            if adding then
                item = { datetime=row.datetime, drawer=row.drawer, page=row.pos0,
                    pos0=row.pos0, pos1=row.pos1, text=row.text }
            end
            item.note = type(row.note) == "string" and row.note or nil
            item.color = row.color
            item.datetime_updated = row.datetimeUpdated
            if adding then
                ui.annotation:updateItemByXPointer(item)
                local index = ui.annotation:addItem(item)
                ui:handleEvent(require("ui/event"):new("AnnotationsModified",
                    { item, nb_highlights_added=1, index_modified=index }))
            else
                ui:handleEvent(require("ui/event"):new("AnnotationsModified", { item }))
            end
            saved[row.key] = digest(item)
            ack.applied[#ack.applied+1] = { serverId=row.serverId, version=row.version, status="applied" }
        end
        for _, row in ipairs(delta.add) do receive(row, true) end
        for _, row in ipairs(delta.edit) do receive(row, false) end
        for _, row in ipairs(delta.delete) do
            local target = live[row.key]
            if deletes and complete and target and previous[row.key] == digest(target)
                and not seen[row.key] then
                for index, item in ipairs(ui.annotation.annotations) do
                    if target == item then
                        ui.bookmark:removeItem(item, index)
                        saved[row.key] = nil
                        ack.deleted[#ack.deleted+1] = { serverId=row.serverId, status="applied" }
                        break
                    end
                end
            else
                skipped = skipped + 1
            end
        end
        return saved, ack, skipped, deferred > 0 or result.more or #delta.delete == 50
    end
    return book, apply
end

return prepare
