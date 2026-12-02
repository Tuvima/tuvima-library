sub Main(args as Dynamic)
    screen = CreateObject("roSGScreen")
    port = CreateObject("roMessagePort")
    screen.SetMessagePort(port)
    scene = screen.CreateScene("MainScene")
    if args <> invalid and args.contentId <> invalid
        scene.launchContentId = args.contentId
    end if
    ' Back on Home asks first; the scene sets exitRequested only after the person chose Exit.
    scene.observeField("exitRequested", port)
    screen.Show()

    while true
        message = Wait(0, port)
        if type(message) = "roSGScreenEvent" and message.IsScreenClosed() then return
        if type(message) = "roSGNodeEvent" and message.getField() = "exitRequested" and message.getData() = true then return
    end while
end sub
