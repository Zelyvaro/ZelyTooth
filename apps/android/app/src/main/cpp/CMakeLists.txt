cmake_minimum_required(VERSION 3.22.1)
project(zelytooth C)

add_library(zelytooth SHARED zelytooth.c)
target_compile_options(zelytooth PRIVATE -O2 -Wall)
