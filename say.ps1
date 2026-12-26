# Показать сообщение на мини-экране:  .\say.ps1 "Сборка готова"
# Без текста — убрать. Программа Мини-PC Монитор должна быть запущена и подключена.
param([string]$Text = '')
$body = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json @{ text = $Text }))
Invoke-RestMethod http://127.0.0.1:5599/api/message -Method Post -ContentType 'application/json; charset=utf-8' -Body $body
