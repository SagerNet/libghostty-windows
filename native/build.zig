const std = @import("std");

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{});
    const optimize = b.standardOptimizeOption(.{});
    const ghostty = b.dependency("ghostty", .{
        .target = target,
        .optimize = optimize,
        .simd = false,
    });
    const module = b.createModule(.{
        .target = target,
        .optimize = optimize,
        .link_libc = true,
        .strip = optimize != .debug,
    });
    module.addCSourceFile(.{ .file = b.path("terminal.c") });
    module.addCMacro("GHOSTTY_STATIC", "");
    module.linkLibrary(ghostty.artifact("ghostty-vt-static"));
    b.installArtifact(b.addLibrary(.{
        .name = "ghostty-windows",
        .linkage = .dynamic,
        .root_module = module,
    }));
    b.getInstallStep().dependOn(&b.addInstallFile(ghostty.path("LICENSE"), "share/Ghostty-LICENSE.txt").step);
}
