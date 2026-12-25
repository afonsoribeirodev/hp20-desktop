# HP20 Desktop. Run "make help" for the list of targets.

DOTNET  ?= dotnet
INSTALL ?= install
CONFIG  ?= Release
ARGS    ?=

PREFIX  ?= /usr/local
BINDIR  ?= $(PREFIX)/bin
LIBDIR  ?= $(PREFIX)/lib
DATADIR ?= $(PREFIX)/share
DESTDIR ?=

NAME    := hp20-desktop
VERSION := $(shell sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)

# Windows only works from a shell such as Git Bash or MSYS2.
ifeq ($(OS),Windows_NT)
RID       ?= win-x64
else ifneq (,$(filter aarch64 arm64,$(shell uname -m)))
RID       ?= linux-arm64
else
RID       ?= linux-x64
endif

ifneq (,$(findstring win,$(RID)))
FRAMEWORK := net10.0-windows10.0.19041.0
EXE       := .exe
else
FRAMEWORK := net10.0
EXE       :=
endif

APPDIR  := build/$(RID)/$(NAME)
STAMP   := build/$(RID)/.built
TARBALL := build/$(NAME)-$(VERSION)-$(RID).tar.gz
SOURCES := Directory.Build.props $(wildcard src/*/*.cs src/*/*.csproj)

.DEFAULT_GOAL := all
.PHONY: all check test run dist install uninstall clean distclean help

all: $(STAMP) ## Build the program into build/ (default)

# "make install" only builds when a source file changed, so it can run under sudo after "make".
$(STAMP): $(SOURCES)
	rm -rf $(APPDIR)
	$(DOTNET) publish src/Hp20.App -f $(FRAMEWORK) -r $(RID) --self-contained -c $(CONFIG) -o $(APPDIR)
	touch $@

check: ## Run the tests
	$(DOTNET) test tests/Hp20.Tests

test: check ## Same as check

run: $(STAMP) ## Run the program; make run ARGS=--demo uses a simulated HP20
	./$(APPDIR)/$(NAME)$(EXE) $(ARGS)

dist: $(TARBALL) ## Make a .tar.gz package in build/

$(TARBALL): $(STAMP)
	tar -czf $@ -C build/$(RID) $(NAME)

ifeq ($(EXE),)
install: $(STAMP) ## Install into PREFIX (/usr/local); DESTDIR is supported
	rm -rf "$(DESTDIR)$(LIBDIR)/$(NAME)"
	$(INSTALL) -d "$(DESTDIR)$(LIBDIR)/$(NAME)" "$(DESTDIR)$(BINDIR)" "$(DESTDIR)$(DATADIR)/applications"
	$(INSTALL) -m 644 $(APPDIR)/* "$(DESTDIR)$(LIBDIR)/$(NAME)"
	chmod 755 "$(DESTDIR)$(LIBDIR)/$(NAME)/$(NAME)"
	ln -sf "$(LIBDIR)/$(NAME)/$(NAME)" "$(DESTDIR)$(BINDIR)/$(NAME)"
	$(INSTALL) -m 644 packaging/$(NAME).desktop "$(DESTDIR)$(DATADIR)/applications/$(NAME).desktop"

uninstall: ## Remove what install put in PREFIX
	rm -rf "$(DESTDIR)$(LIBDIR)/$(NAME)"
	rm -f "$(DESTDIR)$(BINDIR)/$(NAME)" "$(DESTDIR)$(DATADIR)/applications/$(NAME).desktop"
else
install uninstall:
	@echo "make $@ is only for Linux. On Windows, run $(APPDIR)/$(NAME)$(EXE)." >&2; exit 1
endif

clean: ## Remove everything that was built
	rm -rf build src/*/bin src/*/obj tests/*/bin tests/*/obj

distclean: clean ## Also remove the GTK runtime downloaded on Windows
	rm -rf .gtk

help: ## Show this list
	@sed -n 's/^\([a-z]*\):[^#]*## \(.*\)/  \1|\2/p' Makefile | awk -F'|' '{ printf "%-13s %s\n", $$1, $$2 }'
