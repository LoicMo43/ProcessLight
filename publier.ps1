# Publie une nouvelle version sur GitHub : les ProcessLight déjà installés affichent alors « Mise à jour disponible ».
#   .\publier.ps1 -Version 1.2.0 -Notes "- Ce qui change, affiché dans ProcessLight"
# Rien n'est envoyé si un test échoue. En cas de coupure, relancer la même commande.
# Le programme publié est celui que GitHub a compilé à partir du code envoyé, avec sa preuve d'origine. Celui de ce PC ne sert qu'aux tests.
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
if ((Get-Item "$PSScriptRoot\dist\ProcessLight.exe").VersionInfo.FileVersion -ne "$Version.0") { throw "dist\ProcessLight.exe n'est pas en version $Version." }

# ---- Envoyer ----

git add --all
Confirm-Success 'git add'
if (git status --porcelain) { git commit --quiet -m "Version $Version"; Confirm-Success 'git commit' }
git push --quiet origin HEAD
Confirm-Success 'git push'

# ---- Faire compiler par GitHub ----

$commit = "$(git rev-parse HEAD)"
$workflow = 'compiler.yml'
# En cours ou réussie : relancer publier.ps1 après une coupure la reprend, au lieu d'en demander une autre.
function Find-Build {
    $answer = gh run list --repo $repository --workflow $workflow --event workflow_dispatch --commit $commit --limit 1 --json databaseId,conclusion
    Confirm-Success 'La recherche de la compilation'
    ($answer | Out-String | ConvertFrom-Json) | Where-Object { $_.conclusion -in '', 'success' }
}
$build = Find-Build
if (-not $build) {
    gh workflow run $workflow --repo $repository --ref "$(git branch --show-current)"
    Confirm-Success 'La demande de compilation'
    for ($try = 0; -not $build -and $try -lt 12; $try++) { Start-Sleep -Seconds 5; $build = Find-Build }
    if (-not $build) { throw 'GitHub n''a pas commencé la compilation. Relance la même commande.' }
}
"GitHub compile et teste ProcessLight : https://github.com/$repository/actions/runs/$($build.databaseId)"
gh run watch $build.databaseId --repo $repository --interval 10 --exit-status | Out-Null
Confirm-Success 'La compilation sur GitHub'

$folder = Join-Path ([IO.Path]::GetTempPath()) "ProcessLight-$([guid]::NewGuid())"
try {
    gh run download $build.databaseId --repo $repository --name ProcessLight --dir $folder
    Confirm-Success 'Le téléchargement du programme compilé'
    $program = "$folder\ProcessLight.exe"
    if ((Get-Item $program).VersionInfo.FileVersion -ne "$Version.0") { throw "Le programme compilé par GitHub n'est pas en version $Version." }
    gh attestation verify $program --repo $repository --signer-workflow "$repository/.github/workflows/$workflow" --source-digest $commit --deny-self-hosted-runners | Out-Null
    Confirm-Success 'La vérification de la preuve d''origine'
    $hash = 'sha256:' + (Get-FileHash $program -Algorithm SHA256).Hash.ToLowerInvariant()

    # ---- Publier ----

    [IO.File]::WriteAllText("$folder\notes.md", $Notes, (New-Object Text.UTF8Encoding $false))
    gh release create "v$Version" $program --repo $repository --title "ProcessLight $Version" --notes-file "$folder\notes.md" --target $commit
    Confirm-Success 'La publication'
}
finally { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } }

# ---- Constater : ce que ProcessLight lira ----

$latest = Read-GitHub "repos/$repository/releases/latest"
$published = $latest.assets | Where-Object { $_.name -eq 'ProcessLight.exe' }
if ($latest.tag_name -ne "v$Version" -or $published.digest -ne $hash) { throw "GitHub ne propose pas encore la version $Version : vérifie https://github.com/$repository/releases" }
"OK  version $Version en ligne, avec sa preuve d'origine. ProcessLight la proposera dans les 10 minutes si sa fenêtre est ouverte."
