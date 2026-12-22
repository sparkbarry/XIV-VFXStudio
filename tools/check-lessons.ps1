# The lessons tell people which button to click. This checks that every label they put in “ ” is still written like that
# somewhere in the interface, in Chinese and in English, so that renaming a button does not leave a lesson behind.
#   pwsh tools/check-lessons.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$lessons = Join-Path $root "src/VfxEditor.App/Lessons"

$files = Get-ChildItem (Join-Path $root "src") -Recurse -Include *.cs, *.json |
    Where-Object { $_.FullName -notmatch "[\\/](bin|obj|Lessons)[\\/]" -and ($_.Extension -eq ".cs" -or $_.FullName -match "Templates") }
# The Blender add-on's buttons, and those of the lesson window itself
$files = @($files) + @(Get-ChildItem (Join-Path $root "blender") -Recurse -Filter *.py) + @(Get-Item (Join-Path $lessons "LessonGuide.cs"))
$interface = [string]::Join("`n", ($files | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }))
# The add-on writes both languages one after the other: "发送新模型 Send new model"
$interface = $interface -replace 'bl_label = "([^" ]*[^\x00-\x7F]) ([^"]+)"', '"$1¦$2"'
$book = [IO.File]::ReadAllText((Join-Path $lessons "LessonBook.cs"))
# A lesson may also name another one
$titles = [regex]::Matches($book, 'new\( "[a-z-]+", FontAwesomeIcon\.\w+, "([^"]+)"') | ForEach-Object { $_.Groups[1].Value }
$interface += "`n" + [string]::Join("`n", ($titles | ForEach-Object { "`"$_`"" }))

$labels = [regex]::Matches($book + [IO.File]::ReadAllText((Join-Path $lessons "LessonGuide.cs")), '\u201C([^\u201D]+)\u201D') |
    ForEach-Object { $_.Groups[1].Value -split " > " } | Sort-Object -Unique
if ($labels.Count -lt 20) { throw "Only $($labels.Count) labels were found in the lessons: has the way they are written changed?" }
# A whole label: between the quotes of a text and the mark that parts its languages
$missing = @($labels | Where-Object { $interface -cnotmatch ('["¦]' + [regex]::Escape($_) + '["¦]') })
if ($missing.Count -gt 0) {
    $missing | ForEach-Object { Write-Host "Not in the interface: $_" }
    throw "$($missing.Count) of $($labels.Count) labels in the lessons are not in the interface"
}
Write-Host "PASS  $($labels.Count) labels in the lessons are in the interface"
