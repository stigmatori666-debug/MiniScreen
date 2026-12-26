# Показать сообщение на мини-экране:  .\say.ps1 "Сборка готова"
# С ключом -Claude текст идёт в отдельную строку Claude (до 90 знаков).
# Без текста — убрать. Программа Мини-PC Монитор должна быть запущена и подключена.
param([string]$Text = '', [switch]$Claude)
$body = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json @{ text = $Text; from = $(if ($Claude) { 'claude' } else { 'user' }) }))
Invoke-RestMethod http://127.0.0.1:5599/api/message -Method Post -ContentType 'application/json; charset=utf-8' -Body $body
