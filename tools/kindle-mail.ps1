# Private stdin transport for kindle-delivery.mjs. Always require STARTTLS.
$ErrorActionPreference = 'Stop'
try {
    [Console]::InputEncoding = [Text.Encoding]::UTF8
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json -AsHashtable
    $address = [Net.Mail.MailAddress]::new($payload.to)
    if ($address.Host -ne 'kindle.com' -or $address.Address -cne $payload.to) { exit 1 }
    $kind = switch ([IO.Path]::GetExtension($payload.name)) {
        '.epub' { 'application/epub+zip' }
        '.pdf' { 'application/pdf' }
        default { exit 1 }
    }
    $message = [Net.Mail.MailMessage]::new($payload.from, $address.Address)
    $message.Subject = 'Personal document'
    $stream = [IO.MemoryStream]::new([Convert]::FromBase64String($payload.data))
    $message.Attachments.Add([Net.Mail.Attachment]::new($stream, $payload.name, $kind))
    $smtp = [Net.Mail.SmtpClient]::new($payload.host, 587)
    $smtp.EnableSsl = $true
    $smtp.Credentials = [Net.NetworkCredential]::new($payload.user, $payload.password)
    $smtp.Send($message)
} catch {
    exit 1
} finally {
    if ($smtp) { $smtp.Dispose() }
    if ($message) { $message.Dispose() }
    if ($stream) { $stream.Dispose() }
}
