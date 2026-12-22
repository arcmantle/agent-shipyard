package configuration

import rootconfiguration "agent-wayfinder/configuration"

func Paths(workspaceRoot string) []string {
	return rootconfiguration.Paths(workspaceRoot)
}
