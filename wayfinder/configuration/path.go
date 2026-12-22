package configuration

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
)

const (
	ShipyardDirectory = ".agent-shipyard"
	ToolDirectory     = "wayfinder"
	ConfigFileName    = "config.json"
	GitIgnoreFileName = ".gitignore"
	GitIgnoreContent  = "*\n!config.json\n"
)

func Directory(root string) string {
	return filepath.Join(root, ShipyardDirectory, ToolDirectory)
}

func ConfigPath(root string) string {
	return filepath.Join(Directory(root), ConfigFileName)
}

func Paths(workspaceRoot string) []string {
	paths := make([]string, 0, 2)
	home, err := os.UserHomeDir()
	if err == nil && home != "" {
		paths = append(paths, ConfigPath(home))
	}
	return append(paths, ConfigPath(workspaceRoot))
}

func EnsureDirectory(root string) (string, error) {
	directory := Directory(root)
	if err := os.MkdirAll(directory, 0o755); err != nil {
		return "", err
	}
	if err := EnsureGitIgnore(directory); err != nil {
		return "", err
	}
	return directory, nil
}

func EnsureGitIgnore(directory string) error {
	ignorePath := filepath.Join(directory, GitIgnoreFileName)
	file, err := os.OpenFile(ignorePath, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		if errors.Is(err, os.ErrExist) {
			return nil
		}
		return fmt.Errorf("create wayfinder .gitignore: %w", err)
	}
	_, writeErr := file.WriteString(GitIgnoreContent)
	closeErr := file.Close()
	if writeErr != nil {
		_ = os.Remove(ignorePath)
		return fmt.Errorf("write wayfinder .gitignore: %w", writeErr)
	}
	if closeErr != nil {
		_ = os.Remove(ignorePath)
		return fmt.Errorf("close wayfinder .gitignore: %w", closeErr)
	}
	return nil
}
