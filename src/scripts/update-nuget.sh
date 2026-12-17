#!/bin/sh
# Ensures dotnet-outdated-tool is installed and runs it to update NuGet packages.

set -e # Exit immediately if a command exits with a non-zero status.

# Get the script's directory and navigate to project root
SCRIPT_DIR="$( cd "$( dirname "${BASH_SOURCE[0]}" )" && pwd )"
PROJECT_ROOT="$(dirname "$SCRIPT_DIR")"

echo "Checking for dotnet-outdated-tool..."
if ! dotnet tool list -g | grep -q 'dotnet-outdated-tool'; then
    echo "Installing dotnet-outdated-tool..."
    dotnet tool install --global dotnet-outdated-tool
else
    echo "dotnet-outdated-tool is already installed."
fi

echo "Updating NuGet packages for Askyl.Dsm.WebHosting.slnx..."
cd "$PROJECT_ROOT"
# Never a major: a FluentUI major is a migration of its own, and an 11.x Microsoft package pulls the next .NET line.
# Never Roslyn: the analyzer's must stay at or below the compiler of the SDK CI installs (comment in its csproj; above
# it, CS9057 disables every ADWH rule), and its testing packages can pull a newer one. Never System.Composition: it
# stays at the version dotnet format itself ships.
dotnet outdated ./Askyl.Dsm.WebHosting.slnx -u --version-lock Major --exclude Microsoft.CodeAnalysis --exclude System.Composition
echo "Held back on purpose: every major, Microsoft.CodeAnalysis.*, System.Composition.* (reasons in this script)."

echo "NuGet package update process finished."