#!/bin/sh
# Ensures dotnet-outdated-tool is installed and runs it to update NuGet packages.

set -e # Exit immediately if a command exits with a non-zero status.

# Get the script's directory and navigate to project root
SCRIPT_DIR="$( cd "$( dirname "$0" )" && pwd )"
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
dotnet outdated ./Askyl.Dsm.WebHosting.slnx -u --version-lock Major
echo "Held back on purpose: every major (reason in this script)."

# CI restores in locked mode: every project's packages.lock.json, transitive packages included, must match the update
echo "Regenerating the lock files..."
dotnet restore ./Askyl.Dsm.WebHosting.slnx --force-evaluate

echo "NuGet package update process finished."