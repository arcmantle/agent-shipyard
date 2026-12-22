package configuration

import (
	"path/filepath"
	"reflect"
	"testing"

	rootconfiguration "agent-wayfinder/configuration"
)

func TestPathsIncludesWorkspaceWhenUserHomeIsUnavailable(t *testing.T) {
	t.Setenv("HOME", "")
	t.Setenv("USERPROFILE", "")
	workspace := t.TempDir()

	paths := Paths(workspace)
	want := []string{filepath.Join(workspace, rootconfiguration.ShipyardDirectory, rootconfiguration.ToolDirectory, rootconfiguration.ConfigFileName)}
	if !reflect.DeepEqual(paths, want) {
		t.Errorf("configuration paths = %q, want %q", paths, want)
	}
}
