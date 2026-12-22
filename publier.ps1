# Publie une nouvelle version sur GitHub : les ProcessLight déjà installés affichent alors « Mise à jour disponible ».
#   .\publier.ps1 -Version 1.2.0 -Notes "- Ce qui change, affiché dans ProcessLight"
# Rien n'est envoyé si un test échoue. En cas de coupure, relancer la même commande.
param([Parameter(Mandatory)][version]$Version, [Parameter(Mandatory)][string]$Notes)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Confirm-Success([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what a échoué." } }
function Read-GitHub([string]$path) { $answer = gh api $path; Confirm-Success "La lecture de $path"; $answer | Out-String | ConvertFrom-Json }

# ---- Contrôles, avant de changer quoi que ce soit ----

if ($Version.Build -lt 0 -or $Version.Revision -ge 0) { throw 'Il faut trois nombres, par exemple 1.2.0.' }
foreach ($tool in 'git', 'gh') { if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool n'est pas installé." } }
$repository = [regex]::Match([IO.File]::ReadAllText("$PSScriptRoot\src\Updater.cs"), 'Repository = "([^"]*)"').Groups[1].Value
if (-not $repository) { throw 'Le dépôt GitHub n''est pas renseigné dans src\Updater.cs.' }
# L'adresse de l'auteur est visible par tout le monde dans un dépôt public.
if ("$(git config user.email)" -notlike '*@users.noreply.github.com') { throw 'L''adresse de git doit être celle de GitHub en « @users.noreply.github.com », pour ne pas publier la tienne.' }
if ((Read-GitHub "repos/$repository").private) { throw "$repository est privé : ProcessLight ne pourrait pas y lire les mises à jour." }

$app = "$PSScriptRoot\src\App.cs"
$source = [IO.File]::ReadAllText($app)
$before = [version][regex]::Match($source, 'AssemblyVersion\("(\d+\.\d+\.\d+)').Groups[1].Value
if ($Version -lt $before) { throw "La version $Version est plus ancienne que celle du code, $before." }
if (git ls-remote --tags origin "refs/tags/v$Version") { throw "La version $Version est déjà publiée." }
Confirm-Success 'La connexion au dépôt'

# ---- Compiler et tester ----

$source = [regex]::Replace($source, '(Assembly(?:File)?Version)\("[\d.]+"\)', "`$1(`"$Version.0`")")
[IO.File]::WriteAllText($app, $source, (New-Object Text.UTF8Encoding $false))
& "$PSScriptRoot\build.ps1" -Test
$program = "$PSScriptRoot\dist\ProcessLight.exe"
if ((Get-Item $program).VersionInfo.FileVersion -ne "$Version.0") { throw "dist\ProcessLight.exe n'est pas en version $Version." }

# ---- Envoyer ----

git add --all
Confirm-Success 'git add'
if (git status --porcelain) { git commit --quiet -m "Version $Version"; Confirm-Success 'git commit' }
git push --quiet origin HEAD
Confirm-Success 'git push'

$file = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllText($file, $Notes, (New-Object Text.UTF8Encoding $false))
    gh release create "v$Version" $program --repo $repository --title "ProcessLight $Version" --notes-file $file --target "$(git rev-parse HEAD)"
    Confirm-Success 'La publication'
}
finally { Remove-Item $file }

# ---- Constater : ce que ProcessLight lira ----

$latest = Read-GitHub "repos/$repository/releases/latest"
$hash = 'sha256:' + (Get-FileHash $program -Algorithm SHA256).Hash.ToLowerInvariant()
$published = $latest.assets | Where-Object { $_.name -eq 'ProcessLight.exe' }
if ($latest.tag_name -ne "v$Version" -or $published.digest -ne $hash) { throw "GitHub ne propose pas encore la version $Version : vérifie https://github.com/$repository/releases" }
"OK  version $Version en ligne. ProcessLight la proposera dans les 10 minutes si sa fenêtre est ouverte."
