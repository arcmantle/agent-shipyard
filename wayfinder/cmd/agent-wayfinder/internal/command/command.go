package command

import (
	"io"
	"os"
	"path/filepath"
	"strings"

	"agent-wayfinder/cli"
	"agent-wayfinder/configuration"

	"github.com/spf13/cobra"
)

func NewLeaf(use, short string, configure func(*cobra.Command), runCommand func(*cobra.Command, []string, io.Writer, io.Writer) int, standardOutput, standardError io.Writer, exitCode *int) *cobra.Command {
	command := &cobra.Command{
		Use:   use,
		Short: short,
		Run: func(command *cobra.Command, arguments []string) {
			*exitCode = runCommand(command, arguments, standardOutput, standardError)
		},
	}
	configure(command)
	return command
}

func FormatFlag(command *cobra.Command) {
	command.Flags().String("format", "", "output format: text or json")
}

func DatabaseAndFormatFlags(command *cobra.Command) {
	command.Flags().String("database", "", "SQLite database path")
	FormatFlag(command)
}

func Format(command *cobra.Command) (cli.Format, error) {
	value, err := command.Flags().GetString("format")
	if err != nil {
		return "", err
	}
	return cli.ParseFormat(value)
}

func DatabasePathForCommand(command *cobra.Command, workspace string) (string, error) {
	value, err := command.Flags().GetString("database")
	if err != nil {
		return "", err
	}
	return DatabasePath(workspace, value)
}

func DatabasePath(workspace, database string) (string, error) {
	workspaceRoot, err := filepath.Abs(workspace)
	if err != nil {
		return "", err
	}
	if database == "" {
		return filepath.Join(configuration.Directory(workspaceRoot), "graph.db"), nil
	}
	return filepath.Abs(database)
}

func EnsureDatabaseDirectory(workspace, database string) error {
	workspaceRoot, err := filepath.Abs(workspace)
	if err != nil {
		return err
	}
	databasePath, err := filepath.Abs(database)
	if err != nil {
		return err
	}
	directory := filepath.Dir(databasePath)
	if err := os.MkdirAll(directory, 0o755); err != nil {
		return err
	}
	canonicalWorkspace, err := filepath.EvalSymlinks(workspaceRoot)
	if err != nil {
		canonicalWorkspace = workspaceRoot
	}
	canonicalDirectory, err := filepath.EvalSymlinks(directory)
	if err != nil {
		canonicalDirectory = directory
	}
	if withinDirectory(canonicalDirectory, configuration.Directory(canonicalWorkspace)) {
		_, err := configuration.EnsureDirectory(canonicalWorkspace)
		return err
	}
	return nil
}

func withinDirectory(path, root string) bool {
	relative, err := filepath.Rel(root, path)
	if err != nil {
		return false
	}
	return relative == "." || (relative != ".." && !strings.HasPrefix(relative, ".."+string(filepath.Separator)))
}

func WriteError(standardError io.Writer, err error) int {
	if renderErr := cli.RenderError(standardError, err); renderErr != nil {
		return 1
	}
	return cli.ExitCode(err)
}
