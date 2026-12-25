#!/bin/bash

set -euo pipefail

# On macOS, tar adds a ._ entry for every file with extended attributes (NuGet's DLLs carry one), and they shipped to
# the NAS; macOS tar -t hides them. No effect elsewhere
export COPYFILE_DISABLE=1

# -----------------------------------------------------------------------------
# Helper Functions
# -----------------------------------------------------------------------------

# Cleans unwanted build artifacts from a directory.
#
# @param $1 The target directory to clean.
clean_package_artifacts() {
    local target_dir="$1"

    if [ ! -d "$target_dir" ]; then
        return
    fi

    find "$target_dir" -name ".DS_Store" -delete 2>/dev/null || true
    find "$target_dir" -name "Thumbs.db" -delete 2>/dev/null || true
    find "$target_dir" -name "*.tmp" -delete 2>/dev/null || true
    find "$target_dir" -name "*~" -delete 2>/dev/null || true
    find "$target_dir" -name ".vscode" -type d -exec rm -rf {} + 2>/dev/null || true
    find "$target_dir" -name ".vs" -type d -exec rm -rf {} + 2>/dev/null || true
}

# Checks for required command-line tools.
check_dependencies() {
    local missing_deps=0

    for cmd in curl tar dotnet jq shasum pigz; do
        if ! command -v "$cmd" &> /dev/null; then
            printf "❌ Error: Required command '%s' is not installed.\n" "$cmd" >&2
            missing_deps=1
        fi
    done

    if [ "$missing_deps" -eq 1 ]; then
        exit 1
    fi
}

# Checks for required directories.
check_directories() {
    if [ ! -d "$SPK_DIR/package" ]; then
        printf "❌ Error: 'package' directory not found in %s.\n" "$SPK_DIR" >&2
        exit 1
    fi
}

# Extracts the .NET channel version from the installer's appsettings.json.
extract_dotnet_channel_version() {
    local appsettings_path="$PROJECT_DIR/src/Askyl.Dsm.WebHosting.Ui/appsettings.json"

    if [ ! -f "$appsettings_path" ]; then
        printf "❌ Error: Installer appsettings.json not found at %s\n" "$appsettings_path" >&2
        return 1
    fi

    # -e so a missing key fails instead of yielding the string "null", and the assignment is separate
    # from the declaration so its status is jq's own — `local` supplies a status of its own and hides it.
    local version

    if ! version=$(jq -er '.Download.ChannelVersion' "$appsettings_path"); then
        printf "❌ Error: ChannelVersion is missing or unreadable in %s\n" "$appsettings_path" >&2
        return 1
    fi

    # Still reachable: jq -e accepts an empty string, which is neither null nor false.
    if [ -z "$version" ]; then
        printf "❌ Error: Could not extract ChannelVersion from %s\n" "$appsettings_path" >&2
        return 1
    fi

    echo "$version"
}

# Fetches the releases.json of the channel; the JSON is printed to stdout. Never cached: it is one
# request, and the file used to be cached inside package/, so it shipped in the SPK, unused.
get_releases_json() {
    local releases_url="https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/${DOTNET_CHANNEL_VERSION}/releases.json"

    # -f so an HTTP error is a non-zero status rather than an error body that looks like content.
    if ! curl -fsL "$releases_url"; then
        printf "❌ Error: Failed to download release information from %s\n" "$releases_url" >&2
        return 1
    fi
}

# Downloads a file and verifies its checksum. Skips download if the file
# already exists and is valid.
#
# @param $1 The destination path for the file.
# @param $2 The download URL.
# @param $3 The expected SHA512 hash.
download_and_verify() {
    local dest_path="$1"
    local url="$2"
    local expected_hash="$3"
    local filename=$(basename "$dest_path")

    if [ -f "$dest_path" ]; then
        echo "🔎 File '$filename' already exists. Verifying checksum..."

        local existing_hash

        existing_hash=$(shasum -a 512 "$dest_path" | cut -d' ' -f1)

        if [ "$existing_hash" == "$expected_hash" ]; then
            echo "✅ Checksum matches for '$filename'. Skipping download."
            return 0
        else
            echo "⚠️ Checksum mismatch for '$filename'. Re-downloading..."
            rm "$dest_path"
        fi
    fi

    echo "⬇️  Downloading [$filename] from [$url] in [$dest_path]"
    curl -s -L -o "$dest_path" "$url"

    echo "🔎 Verifying checksum for '$filename'..."
    local downloaded_hash

    downloaded_hash=$(shasum -a 512 "$dest_path" | cut -d' ' -f1)

    if [ "$downloaded_hash" != "$expected_hash" ]; then
        printf "❌ FATAL: Checksum mismatch for %s\n" "$filename" >&2
        printf "  Expected: %s\n" "$expected_hash" >&2
        printf "  Got:      %s\n" "$downloaded_hash" >&2
        return 1
    fi

    echo "✅ Checksum for '$filename' is valid."
}


# Downloads the .NET runtimes for all required architectures.
download_dotnet_runtimes() {
    mkdir -p "$RUNTIMES_DOWNLOAD_DIR"
    # An older build cached the releases file here, and package/ ships whatever it holds
    rm -f "$RUNTIMES_DOWNLOAD_DIR"/releases-*.json

    local releases_json

    releases_json=$(get_releases_json)

    if [ -z "$releases_json" ]; then
        printf "❌ Error: Could not get release information.\n" >&2
        return 1
    fi

    # Get the latest runtime version string from the top-level property
    local latest_version_string

    latest_version_string=$(echo "$releases_json" | jq -er '."latest-runtime"')
    if [ -z "$latest_version_string" ]; then
        printf "❌ Error: Could not find 'latest-runtime' in release information for .NET %s\n" "$DOTNET_CHANNEL_VERSION" >&2
        return 1
    fi

    echo "ℹ️ Latest runtime version: $latest_version_string"

    # Find the release object that matches this version
    local latest_release_json

    latest_release_json=$(echo "$releases_json" | jq ".releases[] | select(.\"release-version\" == \"$latest_version_string\")")

    if [ -z "$latest_release_json" ]; then
        printf "❌ Error: Could not find release object for version %s\n" "$latest_version_string" >&2
        return 1
    fi

    local files_json

    if ! files_json=$(echo "$latest_release_json" | jq -e '.["aspnetcore-runtime"].files'); then
        printf "❌ Error: No aspnetcore-runtime files listed for version %s\n" "$latest_version_string" >&2
        return 1
    fi
    local archs=("linux-arm" "linux-arm64" "linux-x64")

    for arch in "${archs[@]}"; do
        echo "--- Processing architecture: $arch ---"

        local expected="aspnetcore-runtime-$arch.tar.gz"
        local file_info

        file_info=$(echo "$files_json" | jq ".[] | select(.rid == \"$arch\" and .name == \"$expected\")") || true
        
        # Fatal, not a warning: skipping ahead packaged whatever archive a previous build had left in the downloads
        # directory — or none — while the build still reported every runtime as downloaded and verified.
        if [ -z "$file_info" ]; then
            printf "❌ Error: Could not find file info for architecture %s in version %s\n" "$arch" "$latest_version_string" >&2
            return 1
        fi

        # -e on all three: a missing field used to become the string "null", and a download was then
        # attempted against a URL of "null" and verified against a hash of "null".
        local filename
        local url
        local hash

        filename=$(echo "$file_info" | jq -er .name)
        url=$(echo "$file_info" | jq -er .url)
        hash=$(echo "$file_info" | jq -er .hash)
        local dest_path="$RUNTIMES_DOWNLOAD_DIR/$filename"

        if ! download_and_verify "$dest_path" "$url" "$hash"; then
            return 1
        fi
    done

    echo "✅ All .NET runtimes are downloaded and verified."
}

# Writes the steps this package adds to Package Center's wizards, one file per wizard and language: DSM falls back on the
# one without a language. The task they create runs wizard/sites-task.sh as root, and DSM refuses a script holding a "%".
#
# @param $1 The folder to write them in.
create_wizards() {
    local target_dir="$1"
    local wizard_dir="$SPK_DIR/wizard"

    if grep -q '%' "$wizard_dir/sites-task.sh"; then
        printf "❌ Error: DSM refuses a task whose script holds a %%: %s\n" "$wizard_dir/sites-task.sh" >&2
        return 1
    fi

    local wizard language languages suffix kind

    # On its own: "set -e" sees no failure inside the list of a "for"
    languages=$(jq -er 'keys[]' "$wizard_dir/texts.json")

    mkdir -p "$target_dir"

    for wizard in install upgrade uninstall; do
        kind=$([ "$wizard" = "uninstall" ] && echo "delete" || echo "save")

        for language in $languages; do
            suffix=$([ "$language" = "enu" ] || echo "_$language")

            jq -n -f "$wizard_dir/steps.jq" --arg wizard "$kind" --arg name "$SITES_TASK_NAME" \
                --rawfile script "$wizard_dir/sites-task.sh" \
                --argjson texts "$(jq --arg language "$language" '.[$language]' "$wizard_dir/texts.json")" \
                --rawfile check "$wizard_dir/task-check.js" \
                --rawfile save "$wizard_dir/task-save.js" \
                --rawfile delete "$wizard_dir/task-delete.js" > "$target_dir/${wizard}_uifile$suffix"
        done
    done
}

# Creates the final SPK package.
create_spk_package() {
    echo "📦 Creating final SPK package..."

    # Final cleanup of package artifacts before packaging
    clean_package_artifacts "$SPK_DIR/package"

    # Go to SPK directory to package from the correct context
    cd "$SPK_DIR"

    # Create package.tgz from package/ directory content
    echo "Creating package.tgz..."
    cd package
    # pigz is a required dependency (check_dependencies)
    tar -cf - . | pigz -2 > ../package.tgz
    cd ..

    # The packaged INFO is the tracked one plus the version, kept out of the source tree
    mkdir -p "$BUILD_DIR/info"
    { echo "version=\"$VERSION\""; cat INFO; } > "$BUILD_DIR/info/INFO"

    create_wizards "$BUILD_DIR/info/WIZARD_UIFILES"

    # Create SPK file
    echo "Creating SPK file: $SPK_FILENAME"
    tar -cf "$BUILD_DIR/${SPK_FILENAME}" \
    -C "$BUILD_DIR/info" INFO WIZARD_UIFILES \
    -C "$SPK_DIR" package.tgz \
    scripts \
    conf \
    PACKAGE_ICON.PNG \
    PACKAGE_ICON_256.PNG \
    LICENSE

    # Clean up temporary archive, generated INFO and wizards
    rm -rf package.tgz "$BUILD_DIR/info"

    local spk_path="$BUILD_DIR/${SPK_FILENAME}"
    local spk_size_mib

    spk_size_mib=$(du -m "$spk_path" | cut -f1)

    printf "✅ SPK package created successfully!\n"
    printf "   -> Path: %s\n" "$spk_path"
    printf "   -> Size: %s MiB\n" "$spk_size_mib"
}

# -----------------------------------------------------------------------------
# Variable Definitions
# -----------------------------------------------------------------------------
readonly PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
readonly SPK_DIR="$PROJECT_DIR/src/spk-project"
readonly BUILD_DIR="$PROJECT_DIR/dist"
readonly PACKAGE_NAME="AskylDsmWebHosting"
# As DSM lists it, and as the application asks for it: ApplicationConstants.SitesTaskName, held together by a test
readonly SITES_TASK_NAME="ASkyl DSM Web Hosting"
readonly UI_PROJECT_DIR="$PROJECT_DIR/src/Askyl.Dsm.WebHosting.Ui"
readonly UI_PUBLISH_DIR="$SPK_DIR/package/admin-ui"
readonly RUNTIMES_DOWNLOAD_DIR="$SPK_DIR/package/runtimes/downloads"

# -----------------------------------------------------------------------------
# Pre-flight Checks (Fail-Fast)
# -----------------------------------------------------------------------------
check_dependencies
check_directories

# -----------------------------------------------------------------------------
# Main Build Script
# -----------------------------------------------------------------------------

# Capture start time
START_TIME=$(date +%s)

echo "🔨 Building Synology SPK package..."

# Clean and create build directory
echo "🧹 Cleaning dist directory..."
rm -rf "$BUILD_DIR"
mkdir -p "$BUILD_DIR"

# <Version> in Directory.Build.props is the only version; the tracked INFO carries none and gets it here
VERSION=$(dotnet msbuild "$UI_PROJECT_DIR" -getProperty:Version | tr -d '[:space:]')

if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    printf "❌ Error: MSBuild returned no x.y.z Version for %s: '%s'\n" "$UI_PROJECT_DIR" "$VERSION" >&2
    exit 1
fi

# The build adds the version to the packaged INFO: one come back in the tracked file, by a merge for instance, would ship
# two. Checked before anything is built
if grep -q '^version=' "$SPK_DIR/INFO"; then
    printf "❌ Error: %s/INFO must carry no version= line, the build adds it\n" "$SPK_DIR" >&2
    exit 1
fi

# Generate timestamp
TIMESTAMP=$(date +"%Y%m%d-%H%M%S")

# Determine SPK filename with version and timestamp
SPK_FILENAME="${PACKAGE_NAME}-v${VERSION}-${TIMESTAMP}.spk"

# Extract .NET Channel Version; under set -e a failure stops the script here
DOTNET_CHANNEL_VERSION=$(extract_dotnet_channel_version)

# Clean and prepare UI directory in package
echo "🧹 Cleaning and preparing UI directory..."
rm -rf "$UI_PUBLISH_DIR"/*
mkdir -p "$UI_PUBLISH_DIR"

# Download .NET Runtimes
if ! download_dotnet_runtimes; then
    exit 1
fi

# Compile and publish UI project
echo "🏗️  Building and publishing UI project..."
cd "$UI_PROJECT_DIR"
# No apphost: the build machine's executable (a macOS one from a Mac); the package starts the dll with its own dotnet
dotnet publish -c Release -o "$UI_PUBLISH_DIR" --self-contained false -p:UseAppHost=false /nr:false

# Remove development-only files from publish output
echo "🧹 Removing development artifacts..."
# The trailing * also takes the client's precompressed .br and .gz copies
find "$UI_PUBLISH_DIR" -name "*Development.json*" -delete 2>/dev/null || true

echo "✅ UI project published to: $UI_PUBLISH_DIR"

create_spk_package

# -----------------------------------------------------------------------------
# Finalization
# -----------------------------------------------------------------------------

# Calculate and display execution time
END_TIME=$(date +%s)
DURATION=$((END_TIME - START_TIME))
MINUTES=$((DURATION / 60))
SECONDS=$((DURATION % 60))

echo "🎉 Build completed!"
printf "⏱️  Execution time: %02d:%02d\n" "$MINUTES" "$SECONDS"